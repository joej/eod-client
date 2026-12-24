// SPDX-License-Identifier: GPL-3.0-or-later
//
// Rain and snow around the player (WorldView.Weather), from the sky file's [rain] and [snow] (daoc-re's weather note,
// RE/79). One mesh of quads, one per drop, each carrying its index in UV2.x; everything else is worked out here from the
// index, so nothing is simulated on the CPU. Each drop has a fixed spot in the world, repeated every 2 × outer radius
// along x and z, so the drops stay where they are as the player walks through them; those outside the ring (inner to
// outer radius round the player) and those past the drawn count are dropped. A drop falls from ceiling to floor
// (relative to the player's feet) at the file's velocity and starts again at the top.
// Rain: a streak drop_length long, top_color at its top, bot_color at its foot, a line of width_px pixels (retail draws
// lines; the width is ours). Snow: a camera-facing flake of flake_radius, at least min_px pixels across (ours), with
// flake_texture; drift_chance % of them sway drift_amount over drift_period seconds (the sway's shape is ours).

shader_type spatial;
render_mode unshaded, blend_mix, depth_draw_never, cull_disabled, shadows_disabled;

uniform vec3 centre;           // the player's feet, world metres
uniform float inner;           // metres
uniform float outer;           // metres
uniform float ceiling;         // metres above the feet
uniform float floor_h;         // metres above the feet (negative: below)
uniform float speed;           // metres per second, downward
uniform float drawn = 0.0;     // how many drops are drawn
uniform bool flakes = false;
uniform float drop_length = 0.5;   // rain: metres
uniform vec4 top_color : source_color = vec4(0.63, 0.63, 0.63, 0.0);
uniform vec4 bot_color : source_color = vec4(0.63, 0.63, 0.63, 0.25);
uniform float width_px = 1.0;
uniform float flake_radius = 0.0125;   // snow: metres
uniform float min_px = 1.0;
uniform vec4 flake_color : source_color = vec4(1.0);
uniform sampler2D flake_texture : source_color, filter_linear;
uniform float drift_chance = 0.5;
uniform float drift_amount = 0.0125;   // metres
uniform float drift_period = 5.0;

varying vec4 tint;

float hash(float n) { return fract(sin(n * 12.9898 + 78.233) * 43758.5453); }

void vertex() {
	float i = UV2.x;
	vec2 seed = vec2(hash(i), hash(i + 0.371));
	float box = 2.0 * outer;
	// The drop's spot relative to the player, from its fixed world spot (repeated every box metres).
	vec2 rel = mod(seed * box - centre.xz + outer, box) - outer;
	float h = ceiling - floor_h;
	float fall = mod(TIME * speed + hash(i + 0.713) * h, h);
	if (flakes && hash(i + 0.917) < drift_chance) {
		float a = TIME * 6.2831853 / drift_period + hash(i + 0.5) * 6.2831853;
		rel += drift_amount * vec2(sin(a), cos(a));
	}
	float d = length(rel);
	vec3 top = vec3(centre.x + rel.x, centre.y + ceiling - fall, centre.z + rel.y);
	if (i >= drawn || d > outer || d < inner) {
		POSITION = vec4(10.0, 10.0, 0.5, 1.0);   // all four corners on one point: nothing drawn
		tint = vec4(0.0);
	} else if (flakes) {
		vec4 v = VIEW_MATRIX * vec4(top, 1.0);
		// At least min_px pixels across: the radius a pixel covers at this depth.
		float px = -v.z * 2.0 / (PROJECTION_MATRIX[1][1] * VIEWPORT_SIZE.y);
		v.xy += (UV - 0.5) * 2.0 * max(flake_radius, px * min_px * 0.5);
		POSITION = PROJECTION_MATRIX * v;
		tint = flake_color;
	} else {
		vec4 a = PROJECTION_MATRIX * VIEW_MATRIX * vec4(top, 1.0);
		vec4 b = PROJECTION_MATRIX * VIEW_MATRIX * vec4(top - vec3(0.0, drop_length, 0.0), 1.0);
		vec2 dir = b.xy / b.w - a.xy / a.w;
		vec2 side = length(dir) > 1e-6 ? normalize(vec2(-dir.y, dir.x)) : vec2(1.0, 0.0);
		vec4 p = UV.y < 0.5 ? a : b;
		p.xy += side * (UV.x - 0.5) * width_px * 2.0 / VIEWPORT_SIZE * p.w;
		POSITION = p;
		tint = mix(top_color, bot_color, UV.y);
	}
}

void fragment() {
	vec4 c = tint;
	if (flakes)
		c *= texture(flake_texture, UV);
	ALBEDO = c.rgb;
	ALPHA = c.a;
}
