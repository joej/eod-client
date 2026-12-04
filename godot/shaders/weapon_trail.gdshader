// SPDX-License-Identifier: GPL-3.0-or-later
//
// A weapon trail (WorldView.Trails): the style's colour (vertex colour) times its stylemap texture, unlit, two-sided,
// blended ONE / INVSRCCOLOR ("screen": black leaves the world unchanged, bright lightens it), clamped on u and v (daoc-re's
// trail answer, 2026-11-30). Godot has no ONE / ONE_MINUS_SRC_COLOR blend; premultiplied alpha with alpha = the brightest
// channel is exact for grey colours and close for others (ours). An untextured trail (no stylemap row) is the colour alone.
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_premul_alpha, shadows_disabled;

uniform sampler2D trail_texture : source_color, repeat_disable, filter_linear_mipmap;
uniform bool textured = true;

void fragment() {
	vec3 c = COLOR.rgb;
	if (textured)
		c *= texture(trail_texture, UV).rgb;
	ALBEDO = c;
	ALPHA = max(c.r, max(c.g, c.b));
}
