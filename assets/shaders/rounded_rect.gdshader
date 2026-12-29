// Recorte de esquinas redondeadas con borde suavizado para ArtworkView (carátulas y su marcador).
// rect_size / radius / slide van en unidades locales del control (dp). Compatible con gl_compatibility.
shader_type canvas_item;

uniform vec2 rect_size = vec2(64.0, 64.0);
uniform float radius = 8.0;
uniform float slide = 0.0;

varying vec2 local_pos;

void vertex() {
	local_pos = VERTEX;
}

void fragment() {
	vec2 half_size = rect_size * 0.5;
	float r = min(radius, min(half_size.x, half_size.y));
	vec2 p = abs(local_pos - vec2(slide, 0.0) - half_size) - (half_size - vec2(r));
	float dist = length(max(p, vec2(0.0))) + min(max(p.x, p.y), 0.0) - r;
	float aa = max(fwidth(dist), 0.0001);
	COLOR.a *= clamp(0.5 - dist / aa, 0.0, 1.0);
}
