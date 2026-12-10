using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Horde;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unified.Numerics;
using Unified.Sim;

namespace Unified.Tests;

/// <summary>
/// The state block is padding-free: every byte a save copies and the checksum reads belongs to a field, so equal
/// states hash equal whatever the runtime left in a gap. C# lays structs out with natural alignment and says nothing
/// when that leaves a gap; this checks each type of the block, recursively.
/// </summary>
[TestClass]
public sealed class LayoutTests
{
    [TestMethod]
    public void StateBlockHasNoPadding()
    {
        AssertNoPadding(typeof(State));
    }

#if NUMBERS_F32 || NUMBERS_FIXED32
    [TestMethod]
    public void FourByteStateIsTheOdinBlockSize() => Assert.AreEqual(404428, Unsafe.SizeOf<State>());
#endif

    [TestMethod]
    public void EventsFitARawEvent()
    {
        foreach (Type type in typeof(Game).Assembly.GetTypes())
        {
            if (!typeof(IEvent).IsAssignableFrom(type) || !type.IsValueType) continue;
            Assert.IsTrue(SizeOf(type) <= RawEvent.MaxSize, $"{type.Name} is {SizeOf(type)} bytes");
        }
    }

    [TestMethod]
    public void StateBlockIsPortable()
    {
        AssertPortable(typeof(State));
    }

    /// <summary>Each table's slot buffer has as many slots as its item buffer has items (both spans take that count).</summary>
    [TestMethod]
    public void TablesBuffersAgree()
    {
        foreach (FieldInfo field in typeof(State).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Type type = field.FieldType;
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Table<,,>)) continue;
            Type[] arguments = type.GetGenericArguments();
            int capacity = SizeOf(arguments[1]) / SizeOf(arguments[0]);
            Assert.AreEqual(capacity * SizeOf(arguments[0]), SizeOf(arguments[1]), $"{field.Name}: items");
            Assert.AreEqual(capacity * SizeOf(typeof(Slot)), SizeOf(arguments[2]), $"{field.Name}: slots");
        }
    }

    // Unmanaged still allows these: a pointer or native-sized integer (a different size per platform, an address no
    // other machine shares) and char (UTF-16, fine but never wanted in a block).
    private static void AssertPortable(Type type)
    {
        Assert.IsFalse(type.IsPointer || type == typeof(nint) || type == typeof(nuint) || type == typeof(char)
            || type.IsFunctionPointer, $"{type} in the state block");
        if (type.IsPrimitive || type.IsEnum) return;
        foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            AssertPortable(field.FieldType);
        }
    }

    private static void AssertNoPadding(Type type)
    {
        if (type.IsPrimitive || type.IsEnum) return;
        int fields = 0;
        foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            AssertNoPadding(field.FieldType);
            fields += SizeOf(field.FieldType);
        }
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } inline) fields *= inline.Length;
        Assert.AreEqual(SizeOf(type), fields, $"{type} has {SizeOf(type) - fields} bytes of padding");
    }

    private static int SizeOf(Type type) =>
        (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(type).Invoke(null, null)!;
}
