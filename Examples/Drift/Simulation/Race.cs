using Unified;
using Unified.Net;

namespace Drift;

internal readonly record struct Drive(int Steer, bool Drift) : IGameInput<Drive> {
    public static int Size => 1;

    public void Encode(Span<byte> destination) {
        ArgumentOutOfRangeException.ThrowIfLessThan(Steer, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Steer, 1);
        destination[0] = (byte)(Steer + 1 + (Drift ? 4 : 0));
    }

    public static Drive Decode(ReadOnlySpan<byte> source) {
        int bits = source[0];
        if (bits > 6 || (bits & 3) == 3) {
            throw new InvalidDataException("Invalid wheel input.");
        }
        return new((bits & 3) - 1, bits >= 4);
    }
}

internal struct Car {
    public PlayerRef Driver;
    public Fix Distance;
    public Fix Speed;
    public Fix Lane;
    public Fix Slide;
    public int Charge;
    public int Boost;
    public int Bump;

    public readonly int Lap => Distance.ToInt32() / Race.Length;
}

internal struct RaceState {
    public Table<Car> Cars;
    public PlayerRef Winner;
    public int FinishTick;
}

internal readonly record struct Crossing(PlayerRef Driver, int Lap);

internal static class Race {
    public const int Hz = 64;
    public const int Drivers = 3;
    public const int Laps = 3;
    public const int Countdown = 3 * Hz;
    public const int Length = 2400;
    public const int Straight = Length / 4;
    public const int Half = Length / 2;
    public const int Rail = 66;
    public const int Pad = Half - 165;
    public const int PadLane = 39;
    public const int PadWidth = 38;
    public const int FullCharge = Hz;
    public const int Ready = Hz / 3;
    private const int ScrapeTicks = Hz / 3;
    private const int MaxSlide = 3;
    private const int BendResistance = 100;
    private const int LineAdvantage = 400;
    private const int Cruise = 4;
    private const int TopSpeed = 7;
    private static readonly Fix Acceleration = Fix.FromRatio(1, 16);
    private static readonly Fix Steering = Fix.FromRatio(3, 8);
    private static readonly Fix Grip = Fix.FromRatio(4, 5);
    private static readonly Fix Loose = Fix.FromRatio(9, 10);

    public static Protocol<Drive> Protocol() => new(0x4452494654000001, Hz, Drivers, StateHash.Match);
    public static Match<RaceState, Drive, Crossing> Start() => new(Drivers, Initialize, Update);
    public static bool Finished(RaceState state) => state.Winner != default;

    private static void Initialize(GameFrame<RaceState, Drive, Crossing> frame) {
        frame.State.Cars = frame.CreateTable<Car>(Drivers);
        var cars = frame.Edit(frame.State.Cars);
        for (int i = 0; i < Drivers; i++) {
            cars.Add(new Car { Driver = frame.PlayerAt(i), Lane = (1 - i) * PadLane });
        }
    }

    private static void Update(GameFrame<RaceState, Drive, Crossing> frame) {
        ref var state = ref frame.State;
        if (frame.Tick <= Countdown || Finished(state)) {
            return;
        }
        var cars = frame.Edit(state.Cars);
        Fix furthest = 0;
        foreach (var id in cars) {
            ref var car = ref cars.Edit(id);
            int before = car.Lap;
            Move(ref car, frame.Input(car.Driver));
            if (car.Lap != before) {
                frame.Emit(new Crossing(car.Driver, car.Lap));
                if (car.Lap == Laps && car.Distance > furthest) {
                    state.Winner = car.Driver;
                    state.FinishTick = frame.Tick;
                    furthest = car.Distance;
                }
            }
        }
        foreach (var id in cars) {
            ref var car = ref cars.Edit(id);
            foreach (var other in cars) {
                if (other.Index > id.Index) {
                    Separate(ref car, ref cars.Edit(other));
                }
            }
        }
    }

    // Distance follows the centre line clockwise. Steering right moves toward the infield.
    public static bool InBend(int distance) => distance % Half is >= Straight / 2 and < Half - Straight / 2;

    private static void Move(ref Car car, Drive input) {
        int distance = car.Distance.ToInt32();
        bool bend = InBend(distance);
        car.Bump = Math.Max(0, car.Bump - 1);
        car.Boost = Math.Max(0, car.Boost - 1);
        if (input.Drift && bend) {
            car.Charge = Math.Min(FullCharge, car.Charge + (car.Lane > 0 ? 2 : 1));
        } else if (!input.Drift) {
            if (car.Charge >= Ready) {
                car.Boost = Math.Max(car.Boost, car.Charge);
            }
            car.Charge = 0;
        }

        Fix target = car.Boost > 0 ? TopSpeed : Cruise;
        if (input.Drift && !bend) {
            target = Cruise - 1;
        }
        car.Speed += Fix.Clamp(target - car.Speed, -Acceleration * 3, Acceleration);
        Fix outward = bend ? car.Speed * car.Speed / BendResistance : 0;
        Fix grip = input.Drift ? Loose : Grip;
        car.Slide = Fix.Clamp((car.Slide + input.Steer * Steering - outward) * grip, -MaxSlide, MaxSlide);
        car.Lane += car.Slide;
        if (Fix.Abs(car.Lane) > Rail) {
            car.Lane = Fix.Clamp(car.Lane, -Rail, Rail);
            car.Slide = -car.Slide / 2;
            if (car.Bump == 0) {
                car.Bump = ScrapeTicks;
                car.Speed /= 2;
                car.Boost = car.Charge = 0;
            }
        }

        // A shorter inside line is worth fighting for. The two boost pads sit on opposite lanes.
        car.Distance += bend ? car.Speed * (1 + car.Lane / LineAdvantage) : car.Speed;
        int pad = distance / Half * Half + Pad;
        int lane = distance % Length < Half ? PadLane : -PadLane;
        if (distance < pad && car.Distance >= pad && Fix.Abs(car.Lane - lane) <= PadWidth / 2) {
            car.Boost = FullCharge;
        }
    }

    private static void Separate(ref Car a, ref Car b) {
        const int clearance = 23;
        const int wheelbase = 40;
        int gap = Math.Abs((a.Distance - b.Distance).ToInt32()) % Length;
        if (Math.Min(gap, Length - gap) >= wheelbase || Fix.Abs(a.Lane - b.Lane) >= clearance) {
            return;
        }
        int side = a.Lane < b.Lane ? -1 : 1;
        Fix push = side * (clearance - Fix.Abs(a.Lane - b.Lane)) / 2;
        a.Lane = Fix.Clamp(a.Lane + push, -Rail, Rail);
        b.Lane = Fix.Clamp(b.Lane - push, -Rail, Rail);
        a.Slide = side;
        b.Slide = -side;
    }
}
