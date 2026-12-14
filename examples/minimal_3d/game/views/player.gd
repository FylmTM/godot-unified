extends Node3D

## View_Player (simulation/extension/frame.odin): the host sets it before _ready, and anew each time it changes.
var data: ViewPlayer:
	set(value):
		data = value
		if is_node_ready():
			_paint()

var _tween: Tween

@onready var body: MeshInstance3D = %Body
@onready var marker: UnifiedView = %UnifiedView


func _ready() -> void:
	_paint()


# A local throw squashes the capsule at once. A teammate's verified view gets only CONFIRMED, on its own clock.
func _sim_event(event: UnifiedEvent, state: UnifiedSession.EventState) -> void:
	if not event is EventBallThrown:
		return
	var local := Unified.session.get_local_index(marker.player) >= 0
	if state != (UnifiedSession.EVENT_EMITTED if local else UnifiedSession.EVENT_CONFIRMED):
		return
	if _tween:
		_tween.kill()
	body.scale = Vector3(1.25, 0.8, 1.25)
	_tween = create_tween()
	_tween.tween_property(body, "scale", Vector3.ONE, 0.25)


func _paint() -> void:
	(body.material_override as StandardMaterial3D).albedo_color = data.color
