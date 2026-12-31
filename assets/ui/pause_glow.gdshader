shader_type canvas_item;

uniform vec4 glow_color : source_color = vec4(0.286275, 0.615686, 1.0, 1.0);
uniform float edge_alpha : hint_range(0.0, 1.0) = 0.55;
uniform float spread = 150.0;
uniform vec2 area = vec2(1080.0, 720.0);

void fragment() {
	vec2 point = UV * area;
	float edge_distance = max(min(min(point.x, area.x - point.x), min(point.y, area.y - point.y)), 0.0);
	float falloff = exp(-4.0 * edge_distance / max(spread, 1.0)) * (1.0 - smoothstep(spread * 0.8, spread, edge_distance));
	COLOR = vec4(glow_color.rgb, edge_alpha * falloff);
}
