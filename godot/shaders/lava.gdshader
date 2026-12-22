// SPDX-License-Identifier: GPL-3.0-or-later
//
// Lava surface for a zone's LAVA bodies (outdoor SECTOR.DAT bodies and dungeon lava planes, built by `mpk water`). The
// retail client draws lava opaque, never with water's alpha, with its own three-texture material from the install's
// water/ folder (daoc-re RE/83, RE/85):
//   base   lavabase.dds    lit by the material: emissive (1.0, 0.518, 0), ambient (0.218, 0.119, 0.064), diffuse white
//   detail lavadetail.dds  modulated x2 (the client's detail rule), scrolling 0.025 UV per second
//   glow   lavaglow.dds    added on top
// all wrapped, combined in display (gamma) space as the fixed-function pipeline does:
//   colour = base x clamp(emissive + ambient_mat x scene ambient + sun x max(N.L, 0), 0, 1) x 2 x detail + glow
// The emissive keeps it bright at night. Ours (inferred): every layer on the surface's one UV set at the same repeat
// (retail's UV1/UV2 are not traced; twice the repeat for the half-size detail read as a busy pattern), the detail
// scrolling along U, and the small
// per-vertex wave shimmer of the material's wave parameters is not drawn. With Classic lighting off the scene ambient and
// sun are the global defaults (0.6 grey, none). Without the three textures (an older library) the body's own texture is
// the base and the detail and glow are neutral.
shader_type spatial;
render_mode cull_disabled, unshaded;

uniform sampler2D albedo_tex : source_color, repeat_enable, filter_linear_mipmap;   // lavabase (or the body's texture)
uniform sampler2D detail_tex : source_color, repeat_enable, filter_linear_mipmap, hint_default_white;
uniform sampler2D glow_tex : source_color, repeat_enable, filter_linear_mipmap, hint_default_black;
uniform bool has_detail = false;
uniform float flow = 0.0;          // the body's own flow, texture repeats per second
uniform float detail_scroll = 0.025;
uniform vec3 emissive = vec3(1.0, 0.518, 0.0);
uniform vec3 ambient_mat = vec3(0.218, 0.119, 0.064);

global uniform vec3 classic_ambient;
global uniform vec3 classic_sun;
global uniform vec3 classic_sun_dir;

varying vec3 world_normal;

void vertex() {
	world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

vec3 to_display(vec3 c) { return pow(max(c, vec3(0.0)), vec3(1.0 / 2.2)); }
vec3 to_linear(vec3 c) { return pow(max(c, vec3(0.0)), vec3(2.2)); }

void fragment() {
	vec2 uv = UV + vec2(0.0, TIME * flow);
	vec3 base = to_display(texture(albedo_tex, uv).rgb);
	vec3 detail = has_detail ? to_display(texture(detail_tex, UV + vec2(TIME * detail_scroll, 0.0)).rgb) * 2.0 : vec3(1.0);
	vec3 glow = to_display(texture(glow_tex, uv).rgb);
	vec3 lit = clamp(emissive + ambient_mat * classic_ambient + classic_sun * max(dot(world_normal, classic_sun_dir), 0.0), 0.0, 1.0);
	vec3 col = clamp(base * lit * detail + glow, 0.0, 1.0);
	ALBEDO = to_linear(col);
}
