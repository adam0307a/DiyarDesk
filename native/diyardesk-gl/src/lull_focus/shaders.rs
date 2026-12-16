// Dedicated OpenGL 3.3 Core GLSL fragment shader for Lull Focus (`lull-focus`).
// Strictly GLSL ES 3.00 compatible via `gl::translate_glsl_330_to_300_es`.

pub const LULL_SURFACE_FRAG: &str = r#"#version 330 core
in vec2 v_uv;
out vec4 fragColor;

uniform vec2 u_res;
uniform float u_time;
uniform float u_scale;
uniform float u_k_goo;
uniform float u_detail_alpha;
uniform float u_focus_blend;
uniform float u_amb_level;
uniform float u_amb_wave;
uniform float u_breathe_pulse;
uniform float u_dnd_anim;
uniform float u_timer_frac;
uniform float u_streak_frac;
uniform float u_audio;
uniform float u_is_dark;
uniform float u_playing;

uniform vec3 u_bg_col;
uniform vec3 u_card_col;
uniform vec3 u_hi_col;
uniform vec3 u_sh_col;
uniform vec3 u_accent_lo;
uniform vec3 u_accent_hi;

uniform vec2 u_pointer;
uniform int u_pointer_on;
uniform int u_hover_id;
uniform int u_press_id;
uniform int u_dnd_on;
uniform int u_card_count;
uniform int u_icon_style;
uniform int u_icon_count;

uniform vec4 u_cards_rect[7];   // cx, cy, hx, hy
uniform float u_cards_r[7];

// Sub-widgets as (cx, cy, hx, hy)
uniform vec4 u_btn_morph;
uniform vec4 u_pill_session;
uniform vec4 u_block_well;
uniform vec4 u_btn_bell;
uniform vec4 u_btn_amb;
uniform vec4 u_timer_dial;
uniform vec4 u_sound_art;
uniform vec4 u_media_pill;
uniform vec4 u_amb_slot;
uniform vec4 u_breathe_well;
uniform vec4 u_dnd_track;
uniform vec4 u_streak_ring;

uniform vec4 u_icons[32];       // x, y, w, h (top-left CSS px)

const float PI = 3.14159265;
const float TAU = 6.28318530;

float hash12(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.x + p3.y) * p3.z);
}

float sdRoundBox(vec2 p, vec2 b, float r) {
    vec2 q = abs(p) - b + vec2(r);
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float sdCircle(vec2 p, float r) {
    return length(p) - r;
}

float sdSegment(vec2 p, vec2 a, vec2 b) {
    vec2 pa = p - a;
    vec2 ba = b - a;
    float h = clamp(dot(pa, ba) / max(dot(ba, ba), 1e-6), 0.0, 1.0);
    return length(pa - ba * h);
}

// Cubic polynomial smooth minimum for viscous liquid bridges
float smin(float a, float b, float k) {
    if (k <= 0.001) {
        return min(a, b);
    }
    float h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * h * k * (1.0 / 6.0);
}

float sceneCards(vec2 p) {
    float d = sdRoundBox(p - u_cards_rect[0].xy, u_cards_rect[0].zw, u_cards_r[0]);
    for (int i = 1; i < 7; i++) {
        if (i >= u_card_count) break;
        float di = sdRoundBox(p - u_cards_rect[i].xy, u_cards_rect[i].zw, u_cards_r[i]);
        d = smin(d, di, u_k_goo);
    }
    return d;
}

vec2 sceneCardsGrad(vec2 p) {
    float e = max(1.0, 1.4 * u_scale);
    float dx = sceneCards(p + vec2(e, 0.0)) - sceneCards(p - vec2(e, 0.0));
    float dy = sceneCards(p + vec2(0.0, e)) - sceneCards(p - vec2(0.0, e));
    return normalize(vec2(dx, dy) + vec2(1e-5, 0.0));
}

// Smooth anti-aliased edge mask (1 inside, 0 outside)
float aaFill(float d) {
    return 1.0 - smoothstep(-0.75, 0.75, d);
}

// Smooth anti-aliased stroke mask
float aaStroke(float d, float half_w) {
    return 1.0 - smoothstep(half_w - 0.65, half_w + 0.65, abs(d));
}

// Clockwise angle from 12 o'clock in [0, TAU)
float clockAngle(vec2 d) {
    float a = atan(d.x, -d.y);
    return mod(a + TAU, TAU);
}

// Distance to a rounded clockwise arc from 12 o'clock spanning `span` radians
float sdClockArc(vec2 d, float radius, float span) {
    float s = clamp(span, 0.0, TAU - 0.0005);
    if (s <= 0.001) {
        return length(d - vec2(0.0, -radius));
    }
    float a = clockAngle(d);
    if (a <= s) {
        return abs(length(d) - radius);
    }
    vec2 p0 = vec2(0.0, -radius);
    vec2 p1 = vec2(sin(s), -cos(s)) * radius;
    return min(length(d - p0), length(d - p1));
}

// Dual-light recessed well shading inside an existing surface
vec3 applyRecessedWell(vec3 base, vec2 p, vec4 rect, float rad, float depth_k, float alpha) {
    float d = sdRoundBox(p - rect.xy, rect.zw, rad);
    float inside = aaFill(d);
    if (inside <= 0.001 || alpha <= 0.001) {
        return base;
    }
    float sc = u_scale;
    float d_sh = sdRoundBox(p - rect.xy - vec2(4.2, 4.8) * sc, rect.zw, rad);
    float d_hi = sdRoundBox(p - rect.xy + vec2(3.6, 4.0) * sc, rect.zw, rad);

    float inner_sh = smoothstep(-0.5, 9.5 * sc, d_sh) * smoothstep(2.0 * sc, -1.0 * sc, d);
    float inner_hi = smoothstep(-0.5, 8.5 * sc, d_hi) * smoothstep(2.0 * sc, -1.0 * sc, d);

    float center_tint = smoothstep(0.0, -min(rect.z, rect.w), d);
    vec3 well_col = mix(base, mix(base, u_sh_col, 0.22 * depth_k), 0.72 + 0.28 * (1.0 - center_tint));
    well_col = mix(well_col, u_sh_col, inner_sh * (0.42 * depth_k));
    well_col = mix(well_col, u_hi_col, inner_hi * (0.52 * depth_k));

    // Crisp rim shadow on upper-left inner edge
    float edge_band = (1.0 - smoothstep(0.0, 2.2 * sc, -d));
    vec2 n = normalize(p - rect.xy + vec2(1e-5));
    float ul = clamp(dot(n, normalize(vec2(-0.7, -0.7))), 0.0, 1.0);
    well_col = mix(well_col, u_sh_col, edge_band * ul * 0.25 * depth_k);

    return mix(base, well_col, inside * alpha);
}

// Raised circular or pill disc on top of card surface
vec3 applyRaisedDisc(vec3 base, vec2 p, vec4 rect, float rad, float elev, float alpha) {
    float sc = u_scale;
    float d = sdRoundBox(p - rect.xy, rect.zw, rad);
    float d_sh = sdRoundBox(p - rect.xy - vec2(4.0, 5.2) * sc * elev, rect.zw, rad);
    float d_hi = sdRoundBox(p - rect.xy + vec2(3.5, 4.0) * sc * elev, rect.zw, rad);

    float sh_glow = (1.0 - smoothstep(-1.5 * sc, 10.5 * sc * elev, d_sh)) * smoothstep(-1.5 * sc, 1.0 * sc, d);
    float hi_glow = (1.0 - smoothstep(-1.5 * sc, 9.0 * sc * elev, d_hi)) * smoothstep(-1.5 * sc, 1.0 * sc, d);

    vec3 out_col = mix(base, u_sh_col, sh_glow * 0.34 * alpha);
    out_col = mix(out_col, u_hi_col, hi_glow * 0.44 * alpha);

    float inside = aaFill(d);
    if (inside > 0.001) {
        vec2 rel = (p - rect.xy) / max(rect.zw, vec2(1.0));
        float pillow = clamp(-(rel.x * 0.52 + rel.y * 0.64) * 0.5 + 0.5, 0.0, 1.0);
        vec3 disc_col = mix(u_card_col, u_hi_col, 0.08 + 0.16 * pillow);
        // Upper-left catchlight rim
        float rim = smoothstep(2.0 * sc, 0.0, -d);
        float ul = clamp(dot(normalize(rel + vec2(1e-5)), normalize(vec2(-0.7, -0.7))), 0.0, 1.0);
        disc_col = mix(disc_col, u_hi_col, rim * ul * 0.48);
        out_col = mix(out_col, disc_col, inside * alpha);
    }
    return out_col;
}

// Metaball SDF inside obsidian soundscape card (coordinates in [-1, 1])
float soundMetaballSdf(vec2 uv) {
    float t = u_time * (0.55 + 0.45 * u_playing) + u_audio * 0.45;
    float r_boost = 1.0 + u_audio * 0.14;

    vec2 c0 = vec2(-0.18 + 0.17 * sin(t * 0.72), -0.04 + 0.16 * cos(t * 0.58));
    vec2 c1 = vec2(0.22 + 0.16 * cos(t * 0.64 + 1.4), 0.14 + 0.18 * sin(t * 0.76 + 0.7));
    vec2 c2 = vec2(0.06 + 0.24 * sin(t * 0.91 + 2.6), -0.22 + 0.16 * cos(t * 0.83 + 1.1));
    vec2 c3 = vec2(-0.28 + 0.14 * cos(t * 0.53 + 4.1), 0.26 + 0.14 * sin(t * 0.69 + 2.3));
    vec2 c4 = vec2(0.36 + 0.06 * sin(t * 1.1), -0.34 + 0.06 * cos(t * 0.9));

    if (u_pointer_on == 1) {
        vec2 p_uv = (u_pointer - u_sound_art.xy) / max(u_sound_art.zw, vec2(1.0));
        if (all(lessThan(abs(p_uv), vec2(1.2)))) {
            vec2 pull = clamp(p_uv, vec2(-0.7), vec2(0.7));
            c0 = mix(c0, pull * 0.65, 0.28);
            c2 = mix(c2, pull * 0.55, 0.22);
        }
    }

    float d0 = length(uv - c0) - 0.34 * r_boost;
    float d1 = length(uv - c1) - 0.29 * r_boost;
    float d2 = length(uv - c2) - 0.24 * r_boost;
    float d3 = length(uv - c3) - 0.19 * r_boost;
    float d4 = length(uv - c4) - 0.085;

    float d = smin(d0, d1, 0.28);
    d = smin(d, d2, 0.26);
    d = smin(d, d3, 0.22);
    d = smin(d, d4, 0.12);
    return d;
}

void main() {
    vec2 px = vec2(v_uv.x * u_res.x, (1.0 - v_uv.y) * u_res.y);
    float sc = max(0.45, u_scale);

    // 1. Soft porcelain backdrop with gentle top-left studio skylight
    float sky_grad = clamp((1.0 - v_uv.x) * 0.45 + v_uv.y * 0.55, 0.0, 1.0);
    vec3 col = mix(u_bg_col * (u_is_dark > 0.5 ? 0.95 : 0.98), mix(u_bg_col, u_hi_col, u_is_dark > 0.5 ? 0.06 : 0.18), sky_grad);

    // 2. Desktop icon adaptive cradles
    if (u_icon_style < 2 && u_icon_count > 0) {
        float pad = 8.0 * sc;
        float irad = 14.0 * sc;
        for (int i = 0; i < 32; i++) {
            if (i >= u_icon_count) break;
            vec4 ic = u_icons[i];
            if (ic.z <= 1.0 || ic.w <= 1.0) continue;
            vec2 ic_c = ic.xy + ic.zw * 0.5;
            vec2 ic_h = ic.zw * 0.5 + vec2(pad);
            vec4 ir = vec4(ic_c, ic_h);
            if (u_icon_style == 0) {
                col = applyRecessedWell(col, px, ir, irad, 0.55, 0.72);
            } else {
                col = applyRaisedDisc(col, px, ir, irad, 0.65, 0.68);
            }
        }
    }

    // 3. Primary Liquid Metaball Card Field + Dual-Light Soft UI Shadows
    float d_cards = sceneCards(px);

    // Soft ambient shadow (lower-right) & soft bloom highlight (upper-left)
    float d_sh = sceneCards(px - vec2(10.0, 13.0) * sc);
    float d_hi = sceneCards(px + vec2(8.0, 8.0) * sc);

    float sh_mask = (1.0 - smoothstep(-2.0 * sc, 25.0 * sc, d_sh)) * smoothstep(-1.5 * sc, 1.5 * sc, d_cards);
    float hi_mask = (1.0 - smoothstep(-2.0 * sc, 17.0 * sc, d_hi)) * smoothstep(-1.5 * sc, 1.5 * sc, d_cards);

    // Crisp contact shadow immediately beneath card rims
    float d_contact = sceneCards(px - vec2(2.5, 4.0) * sc);
    float contact_mask = (1.0 - smoothstep(-1.0 * sc, 7.0 * sc, d_contact)) * smoothstep(-1.0 * sc, 1.0 * sc, d_cards);

    col = mix(col, u_sh_col, sh_mask * (u_is_dark > 0.5 ? 0.54 : 0.40));
    col = mix(col, u_sh_col, contact_mask * (u_is_dark > 0.5 ? 0.36 : 0.22));
    col = mix(col, u_hi_col, hi_mask * (u_is_dark > 0.5 ? 0.12 : 0.44));

    // Warm coral glow cast onto porcelain beneath active Focus CTA pill
    if (u_card_count > 1 && u_focus_blend > 0.01 && u_detail_alpha > 0.01) {
        vec4 fp = u_cards_rect[1];
        float d_fp_glow = sdRoundBox(px - fp.xy - vec2(0.0, 7.0 * sc), fp.zw, u_cards_r[1]);
        float fp_halo = (1.0 - smoothstep(-2.0 * sc, 26.0 * sc, d_fp_glow)) * smoothstep(-1.0 * sc, 2.0 * sc, d_cards);
        col = mix(col, mix(u_accent_lo, u_accent_hi, 0.5), fp_halo * 0.28 * u_focus_blend * u_detail_alpha);
    }

    // Card bodies (inside d_cards < 0)
    float card_mask = aaFill(d_cards);
    if (card_mask > 0.001) {
        vec2 g = sceneCardsGrad(px);
        float ul = clamp(dot(-g, normalize(vec2(-0.7, -0.7))), 0.0, 1.0);
        float br = clamp(dot(-g, normalize(vec2(0.7, 0.7))), 0.0, 1.0);

        // Subtle convex pillow curvature
        float pillow = smoothstep(0.0, -48.0 * sc, d_cards);
        vec3 surf = mix(u_card_col, mix(u_card_col, u_hi_col, u_is_dark > 0.5 ? 0.07 : 0.30), 0.25 + 0.50 * pillow);
        surf = mix(surf, u_hi_col, ul * (u_is_dark > 0.5 ? 0.10 : 0.45) * smoothstep(5.5 * sc, 0.0, -d_cards));
        surf = mix(surf, u_sh_col, br * (u_is_dark > 0.5 ? 0.18 : 0.12) * smoothstep(4.5 * sc, 0.0, -d_cards));

        // Focus CTA pill (card[1]) idle recessed well <-> active luminous coral pill
        if (u_card_count > 1 && u_detail_alpha > 0.01) {
            float d_fp = sdRoundBox(px - u_cards_rect[1].xy, u_cards_rect[1].zw, u_cards_r[1]);
            float fp_in = aaFill(d_fp) * smoothstep(u_k_goo * 0.4 + 0.5, 0.0, u_k_goo);
            if (fp_in > 0.001) {
                vec4 fp = u_cards_rect[1];
                vec3 idle_well = applyRecessedWell(surf, px, fp, u_cards_r[1], 0.92, 1.0);
                vec2 rel_fp = (px - fp.xy) / max(fp.zw, vec2(1.0));
                float grad_t = clamp(0.5 - rel_fp.y * 0.55 - rel_fp.x * 0.25, 0.0, 1.0);
                vec3 coral_pill = mix(u_accent_hi, u_accent_lo, grad_t);
                // Top inner specular highlight & soft lower depth
                float fp_rim = smoothstep(3.2 * sc, 0.0, -d_fp);
                float fp_ul = clamp(dot(normalize(rel_fp + vec2(1e-5)), normalize(vec2(-0.5, -0.85))), 0.0, 1.0);
                coral_pill = mix(coral_pill, vec3(1.0, 0.90, 0.84), fp_rim * fp_ul * 0.45);
                if (u_hover_id == 9) {
                    coral_pill = mix(coral_pill, vec3(1.0), 0.07);
                }
                vec3 fp_col = mix(idle_well, coral_pill, u_focus_blend);
                surf = mix(surf, fp_col, fp_in * u_detail_alpha);

                // Leading indicator inside Focus pill (glowing white dot when active, '+' when idle)
                vec2 dot_c = vec2(fp.x - mix(46.0 * sc, 80.0 * sc, u_focus_blend), fp.y);
                float d_dot = sdCircle(px - dot_c, 3.0 * sc);
                float d_plus = min(
                    sdRoundBox(px - dot_c, vec2(5.2 * sc, 1.15 * sc), 0.9 * sc),
                    sdRoundBox(px - dot_c, vec2(1.15 * sc, 5.2 * sc), 0.9 * sc)
                );
                float m_dot = aaFill(d_dot) * u_focus_blend;
                float m_plus = aaFill(d_plus) * (1.0 - u_focus_blend);
                vec3 idle_ink = u_is_dark > 0.5 ? vec3(0.75, 0.78, 0.82) : vec3(0.32, 0.35, 0.34);
                surf = mix(surf, vec3(1.0, 0.96, 0.92), m_dot * fp_in * u_detail_alpha);
                surf = mix(surf, idle_ink, m_plus * fp_in * u_detail_alpha);
            }
        }

        // '+' Circular button glyph on card[2]
        if (u_card_count > 2 && u_detail_alpha > 0.01) {
            vec4 pb = u_cards_rect[2];
            float d_pb = sdRoundBox(px - pb.xy, pb.zw, u_cards_r[2]);
            float pb_in = aaFill(d_pb);
            if (pb_in > 0.001) {
                if (u_press_id == 10 || u_hover_id == 10) {
                    float amt = u_press_id == 10 ? 0.14 : 0.06;
                    surf = mix(surf, u_sh_col, amt * pb_in);
                }
                float arm = 6.2 * sc;
                float th = 1.15 * sc;
                float d_plus = min(
                    sdRoundBox(px - pb.xy, vec2(arm, th), th * 0.7),
                    sdRoundBox(px - pb.xy, vec2(th, arm), th * 0.7)
                );
                vec3 ink = u_is_dark > 0.5 ? vec3(0.84, 0.87, 0.90) : vec3(0.34, 0.37, 0.36);
                surf = mix(surf, ink, aaFill(d_plus) * pb_in * u_detail_alpha * 0.85);
            }
        }

        col = mix(col, surf, card_mask);
    }

    // 4. Crisp Interior Sub-Widgets (faded in with u_detail_alpha)
    float da = u_detail_alpha;
    if (da > 0.01) {
        vec3 ink_mid = u_is_dark > 0.5 ? vec3(0.76, 0.80, 0.84) : vec3(0.33, 0.36, 0.35);
        vec3 ink_soft = u_is_dark > 0.5 ? vec3(0.55, 0.59, 0.63) : vec3(0.46, 0.50, 0.49);

        // 4A. Hero header buttons: Morph Replay & Session Badge
        col = applyRaisedDisc(col, px, u_btn_morph, u_btn_morph.z, u_press_id == 1 ? 0.3 : 0.7, da);
        {
            // Circular droplet/refresh arc icon inside btn_morph
            vec2 dp = px - u_btn_morph.xy;
            float r_ico = u_btn_morph.z * 0.40;
            float a = atan(dp.y, dp.x);
            float arc_gap = step(-2.2, a);
            float d_arc = abs(length(dp) - r_ico);
            float m_arc = aaStroke(d_arc, 0.9 * sc) * arc_gap;
            vec2 tip = vec2(cos(-2.2), sin(-2.2)) * r_ico;
            float m_dot = aaFill(sdCircle(dp - tip, 1.3 * sc));
            col = mix(col, ink_mid, max(m_arc, m_dot) * da * 0.85);
        }

        col = applyRecessedWell(col, px, u_pill_session, u_pill_session.z, 0.75, da);

        // 4B. Current block recessed bar + Bell & Ambience buttons
        col = applyRecessedWell(col, px, u_block_well, u_block_well.w, 0.95, da);
        col = applyRaisedDisc(col, px, u_btn_bell, u_btn_bell.z, u_press_id == 3 ? 0.25 : 0.8, da);
        col = applyRaisedDisc(col, px, u_btn_amb, u_btn_amb.z, u_press_id == 4 ? 0.25 : 0.8, da);

        // Bell icon inside u_btn_bell
        {
            vec2 dp = px - u_btn_bell.xy;
            float s_ico = u_btn_bell.z * 0.56;
            float d_dome = sdRoundBox(dp - vec2(0.0, -0.08 * s_ico), vec2(0.42 * s_ico, 0.44 * s_ico), 0.38 * s_ico);
            float d_rim = sdRoundBox(dp - vec2(0.0, 0.36 * s_ico), vec2(0.62 * s_ico, 0.10 * s_ico), 0.08 * s_ico);
            float d_clap = sdCircle(dp - vec2(0.0, 0.56 * s_ico), 0.15 * s_ico);
            float bell_m = aaStroke(min(d_dome, d_rim), 0.85 * sc);
            bell_m = max(bell_m, aaFill(d_clap));
            if (u_dnd_on == 1) {
                float d_slash = sdSegment(dp, vec2(-0.62 * s_ico, -0.58 * s_ico), vec2(0.62 * s_ico, 0.58 * s_ico));
                bell_m = max(bell_m, aaStroke(d_slash, 0.85 * sc));
            }
            vec3 bell_col = u_dnd_on == 1 ? mix(ink_mid, u_accent_lo, 0.45) : ink_mid;
            col = mix(col, bell_col, bell_m * da * 0.9);
        }

        // Slider equalizer icon inside u_btn_amb
        {
            vec2 dp = px - u_btn_amb.xy;
            float s_ico = u_btn_amb.z * 0.55;
            float t1 = sdSegment(dp, vec2(-0.62 * s_ico, -0.28 * s_ico), vec2(0.62 * s_ico, -0.28 * s_ico));
            float t2 = sdSegment(dp, vec2(-0.62 * s_ico, 0.28 * s_ico), vec2(0.62 * s_ico, 0.28 * s_ico));
            float k1 = sdCircle(dp - vec2(-0.22 * s_ico, -0.28 * s_ico), 0.18 * s_ico);
            float k2 = sdCircle(dp - vec2(0.24 * s_ico, 0.28 * s_ico), 0.18 * s_ico);
            float sl_m = max(aaStroke(min(t1, t2), 0.8 * sc), aaFill(min(k1, k2)));
            col = mix(col, ink_mid, sl_m * da * 0.88);
        }

        // 4C. Circular Focus Timer Dial
        col = applyRaisedDisc(col, px, u_timer_dial, u_timer_dial.z, 1.05, da);
        {
            vec2 dp = px - u_timer_dial.xy;
            float ring_r = u_timer_dial.z * 0.80;

            // Fine recessed hairline circular track
            float d_track = abs(length(dp) - ring_r);
            float track_m = aaStroke(d_track, 1.45 * sc);
            col = mix(col, mix(u_sh_col, ink_soft, 0.35), track_m * 0.45 * da);

            // 4 subtle tick marks at 12, 3, 6, 9 o'clock
            float t_top = sdSegment(dp, vec2(0.0, -ring_r + 3.0 * sc), vec2(0.0, -ring_r + 7.5 * sc));
            float t_bot = sdSegment(dp, vec2(0.0, ring_r - 3.0 * sc), vec2(0.0, ring_r - 7.5 * sc));
            float t_lft = sdSegment(dp, vec2(-ring_r + 3.0 * sc, 0.0), vec2(-ring_r + 7.5 * sc, 0.0));
            float t_rgt = sdSegment(dp, vec2(ring_r - 3.0 * sc, 0.0), vec2(ring_r - 7.5 * sc, 0.0));
            float d_ticks = min(min(t_top, t_bot), min(t_lft, t_rgt));
            col = mix(col, ink_soft, aaStroke(d_ticks, 0.75 * sc) * 0.55 * da);

            // Clockwise glowing coral progress arc
            float span = clamp(u_timer_frac, 0.0, 1.0) * TAU;
            float d_arc = sdClockArc(dp, ring_r, span);
            float arc_glow = 1.0 - smoothstep(1.0 * sc, 9.0 * sc, d_arc);
            col = mix(col, mix(u_accent_lo, u_accent_hi, 0.45), arc_glow * 0.28 * da);
            float arc_m = aaStroke(d_arc, 1.9 * sc);
            col = mix(col, mix(u_accent_lo, u_accent_hi, 0.35), arc_m * da);

            // Small coral flame/droplet dot just beneath 12 o'clock
            vec2 flame_c = vec2(0.0, -ring_r + 14.0 * sc);
            float d_fl = sdCircle(dp - flame_c, 2.7 * sc);
            col = mix(col, u_accent_lo, aaFill(d_fl) * da);
        }

        // 4D. Dark Obsidian Soundscape Card with 3D Glossy Coral Liquid Metaballs
        {
            vec4 sa = u_sound_art;
            float sa_rad = 18.0 * sc;
            float d_sa = sdRoundBox(px - sa.xy, sa.zw, sa_rad);
            float d_sa_sh = sdRoundBox(px - sa.xy - vec2(4.0, 6.0) * sc, sa.zw, sa_rad);
            float sa_sh_m = (1.0 - smoothstep(-1.0 * sc, 12.0 * sc, d_sa_sh)) * smoothstep(-1.0 * sc, 1.0 * sc, d_sa);
            col = mix(col, u_sh_col, sa_sh_m * 0.42 * da);

            float sa_in = aaFill(d_sa);
            if (sa_in > 0.001) {
                vec2 uv_sa = (px - sa.xy) / max(sa.zw, vec2(1.0));
                float bg_v = clamp(0.5 - uv_sa.y * 0.4 + uv_sa.x * 0.25, 0.0, 1.0);
                vec3 obs = mix(vec3(0.075, 0.082, 0.095), vec3(0.145, 0.155, 0.172), bg_v);

                // Metaball liquid field
                float dm = soundMetaballSdf(uv_sa);
                // Ambient coral spill on dark obsidian floor
                float amb_spill = exp(-max(dm, 0.0) * 5.2);
                obs += mix(u_accent_hi, u_accent_lo, 0.35) * amb_spill * 0.36;

                // Crisp 3D gel shading inside metaball boundary
                float gel_m = 1.0 - smoothstep(-0.028, 0.014, dm);
                if (gel_m > 0.001) {
                    float e = 0.022;
                    float gx = soundMetaballSdf(uv_sa + vec2(e, 0.0)) - soundMetaballSdf(uv_sa - vec2(e, 0.0));
                    float gy = soundMetaballSdf(uv_sa + vec2(0.0, e)) - soundMetaballSdf(uv_sa - vec2(0.0, e));
                    vec2 gn = normalize(vec2(gx, gy) + vec2(1e-5, 0.0));
                    float nz = sqrt(clamp(1.0 - clamp(-dm * 2.4, 0.0, 0.72), 0.12, 1.0));
                    vec3 n3 = normalize(vec3(gn * 0.72, nz));
                    vec3 ldir = normalize(vec3(-0.55, -0.62, 0.56));
                    float diff = clamp(dot(n3, ldir), 0.0, 1.0);
                    vec3 hdir = normalize(ldir + vec3(0.0, 0.0, 1.0));
                    float spec = pow(clamp(dot(n3, hdir), 0.0, 1.0), 18.0);
                    float fres = pow(1.0 - clamp(n3.z, 0.0, 1.0), 2.2);

                    vec3 peach = mix(u_accent_hi, vec3(1.0, 0.87, 0.76), 0.52);
                    vec3 gel = mix(u_accent_hi * 0.72, u_accent_lo, diff * 0.82);
                    gel = mix(gel, peach, pow(diff, 2.0) * 0.58 + spec * 0.48);
                    gel = mix(gel, u_accent_hi * 0.55, fres * 0.45);
                    obs = mix(obs, gel, gel_m);
                }

                // Top-right white circular micro-badge with tiny coral dot
                vec2 bc = sa.xy + vec2(sa.z - 12.0 * sc, -sa.w + 12.0 * sc);
                float d_badge = sdCircle(px - bc, 5.2 * sc);
                obs = mix(obs, vec3(0.95, 0.96, 0.96), aaFill(d_badge));
                obs = mix(obs, u_accent_lo, aaFill(sdCircle(px - bc, 2.1 * sc)));

                // Subtle inner rim depth
                float sa_rim = 1.0 - smoothstep(0.0, 2.5 * sc, -d_sa);
                obs = mix(obs, vec3(0.03, 0.035, 0.04), sa_rim * 0.45);

                col = mix(col, obs, sa_in * da);
            }
        }

        // 4E. Media Control Pill (Prev + Play/Pause)
        col = applyRaisedDisc(col, px, u_media_pill, u_media_pill.w, 0.85, da);
        {
            vec2 mp = u_media_pill.xy;
            float ox = u_media_pill.z * 0.42;
            // Left: 'prev' triangle pointing left + vertical bar
            vec2 pl = px - (mp - vec2(ox, 0.0));
            float sz = 4.2 * sc;
            float bar = sdRoundBox(pl - vec2(-sz * 0.85, 0.0), vec2(0.85 * sc, sz * 0.72), 0.5 * sc);
            // Simple crisp left-pointing chevron
            float chev1 = sdSegment(pl, vec2(sz * 0.6, -sz * 0.68), vec2(-sz * 0.35, 0.0));
            float chev2 = sdSegment(pl, vec2(-sz * 0.35, 0.0), vec2(sz * 0.6, sz * 0.68));
            float m_prev = max(aaFill(bar), aaStroke(min(chev1, chev2), 0.95 * sc));
            col = mix(col, ink_mid, m_prev * da * 0.88);

            // Right: Pause bars (playing) or Play triangle (paused)
            vec2 pr = px - (mp + vec2(ox, 0.0));
            if (u_playing > 0.5) {
                float b1 = sdRoundBox(pr - vec2(-2.2 * sc, 0.0), vec2(1.1 * sc, 4.0 * sc), 0.6 * sc);
                float b2 = sdRoundBox(pr - vec2(2.2 * sc, 0.0), vec2(1.1 * sc, 4.0 * sc), 0.6 * sc);
                col = mix(col, ink_mid, aaFill(min(b1, b2)) * da * 0.92);
            } else {
                float t1 = sdSegment(pr, vec2(-2.5 * sc, -4.0 * sc), vec2(3.4 * sc, 0.0));
                float t2 = sdSegment(pr, vec2(3.4 * sc, 0.0), vec2(-2.5 * sc, 4.0 * sc));
                float t3 = sdSegment(pr, vec2(-2.5 * sc, -4.0 * sc), vec2(-2.5 * sc, 4.0 * sc));
                col = mix(col, u_accent_lo, aaStroke(min(min(t1, t2), t3), 1.05 * sc) * da * 0.95);
            }
        }

        // 4F. Secondary Cards (Ambience, Breathe, DND, Streak) when u_card_count > 3
        if (u_card_count > 3) {
            // Ambience droplet/wave glyph above "64%"
            {
                vec4 ac = u_cards_rect[3];
                vec2 ac_top = vec2(ac.x, ac.y - ac.w + 20.0 * sc);
                float d_ring = abs(sdCircle(px - ac_top, 3.6 * sc));
                float d_drop = sdCircle(px - (ac_top + vec2(0.0, 2.2 * sc)), 1.6 * sc);
                col = mix(col, ink_mid, max(aaStroke(d_ring, 0.85 * sc), aaFill(d_drop)) * da * 0.82);
            }

            // Ambience vertical recessed slot + glowing coral liquid column
            vec4 slot = u_amb_slot;
            float s_rad = slot.z;
            col = applyRecessedWell(col, px, slot, s_rad, 1.08, da);
            {
                float d_slot = sdRoundBox(px - slot.xy, slot.zw, s_rad);
                float slot_in = aaFill(d_slot);

                float fill_h = clamp(u_amb_level, 0.04, 0.98) * (slot.w * 2.0);
                float bot_y = slot.y + slot.w;
                float top_y = bot_y - fill_h;
                float wave = sin((px.x - slot.x) * 0.14 / sc + u_time * 3.1) * (1.1 + 3.2 * u_amb_wave) * sc;
                float surf_y = top_y + wave;

                // Soft coral glow bleeding onto surrounding porcelain tube walls
                float liq_box = sdRoundBox(
                    px - vec2(slot.x, (surf_y + bot_y) * 0.5),
                    vec2(slot.z, max((bot_y - surf_y) * 0.5, 2.0 * sc)),
                    s_rad * 0.85
                );
                float wall_glow = (1.0 - smoothstep(-2.0 * sc, 22.0 * sc, liq_box)) * (1.0 - slot_in * 0.5);
                col = mix(col, mix(u_accent_lo, u_accent_hi, 0.45), wall_glow * 0.16 * da);

                if (slot_in > 0.001) {
                    float below_surf = 1.0 - smoothstep(-1.2 * sc, 1.2 * sc, surf_y - px.y);
                    if (below_surf > 0.001) {
                        float rx = (px.x - slot.x) / max(slot.z, 1.0);
                        float ry = clamp((px.y - surf_y) / max(fill_h, 1.0), 0.0, 1.0);
                        vec3 liq_col = mix(u_accent_hi, u_accent_lo, 0.28 + 0.55 * ry);
                        // Core luminance + vertical glass specular highlight on left edge
                        float core = 1.0 - smoothstep(0.0, 0.95, abs(rx));
                        liq_col = mix(liq_col, mix(u_accent_hi, vec3(1.0, 0.90, 0.82), 0.42), core * 0.42);
                        float spec_bar = exp(-pow((rx + 0.46) * 4.5, 2.0));
                        liq_col = mix(liq_col, vec3(1.0, 0.94, 0.89), spec_bar * 0.45);
                        // Bright meniscus rim right at top wave
                        float meniscus = exp(-abs(px.y - surf_y) / (2.5 * sc));
                        liq_col = mix(liq_col, vec3(1.0, 0.88, 0.78), meniscus * 0.55);

                        col = mix(col, liq_col, slot_in * below_surf * da * 0.94);
                    }
                }
            }

            // Breathe concave crater + pulsing multi-ring coral orb
            col = applyRecessedWell(col, px, u_breathe_well, u_breathe_well.z, 1.05, da);
            {
                vec2 bp = px - u_breathe_well.xy;
                float br_r = u_breathe_well.z;
                float dist = length(bp);
                float orb_r = br_r * mix(0.24, 0.70, clamp(u_breathe_pulse, 0.0, 1.0));

                float dish_m = aaFill(sdCircle(px - u_breathe_well.xy, br_r * 1.12));
                // Radiant warm coral halo illuminating the concave dish
                float halo = exp(-dist / max(orb_r * 0.95, 4.0 * sc)) * 0.58;
                vec3 orb_col = mix(u_accent_hi, u_accent_lo, 0.35);
                col = mix(col, mix(col, orb_col, 0.72), halo * dish_m * da);

                // Dense luminous core
                float core_m = 1.0 - smoothstep(orb_r * 0.25, orb_r * 0.95, dist);
                vec3 core_col = mix(u_accent_lo, vec3(1.0, 0.82, 0.72), 0.28 + 0.35 * (1.0 - dist / max(orb_r, 1.0)));
                col = mix(col, core_col, core_m * 0.88 * dish_m * da);
            }

            // Do Not Disturb recessed track + sliding coral fill & raised porcelain knob
            {
                vec4 trk = u_dnd_track;
                float tr_rad = trk.w;
                col = applyRecessedWell(col, px, trk, tr_rad, 0.95, da);

                float d_trk = sdRoundBox(px - trk.xy, trk.zw, tr_rad);
                float trk_in = aaFill(d_trk);
                if (u_dnd_anim > 0.01) {
                    // Warm glow cast onto surrounding card
                    float trk_glow = (1.0 - smoothstep(-2.0 * sc, 16.0 * sc, d_trk)) * (1.0 - trk_in * 0.5);
                    col = mix(col, mix(u_accent_lo, u_accent_hi, 0.4), trk_glow * 0.22 * u_dnd_anim * da);
                }
                if (trk_in > 0.001 && u_dnd_anim > 0.01) {
                    vec2 rel = (px - trk.xy) / max(trk.zw, vec2(1.0));
                    vec3 on_col = mix(u_accent_hi, u_accent_lo, clamp(0.4 + rel.x * 0.35 - rel.y * 0.2, 0.0, 1.0));
                    float inner_sh = smoothstep(0.0, 4.0 * sc, -d_trk);
                    on_col = mix(mix(on_col, u_sh_col, 0.22), on_col, inner_sh);
                    col = mix(col, on_col, trk_in * u_dnd_anim * da);
                }

                // Sliding raised knob
                float knob_r = trk.w * 0.78;
                float travel = (trk.z - trk.w) * 0.95;
                float kx = trk.x + mix(-travel, travel, u_dnd_anim);
                vec4 knob_rect = vec4(kx, trk.y, knob_r, knob_r);
                col = applyRaisedDisc(col, px, knob_rect, knob_r, 0.85, da);
            }

            // Day Streak recessed circular groove + raised center disc + coral progress arc
            {
                vec4 sr = u_streak_ring;
                float outer_r = sr.z;
                float inner_r = sr.z * 0.76;
                float mid_r = (outer_r + inner_r) * 0.5;
                float groove_hw = (outer_r - inner_r) * 0.5;

                // Recessed circular groove
                col = applyRecessedWell(col, px, sr, outer_r, 0.92, da);

                // Coral streak progress arc inside groove
                vec2 sp = px - sr.xy;
                float span = clamp(u_streak_frac, 0.02, 1.0) * TAU;
                float d_arc = sdClockArc(sp, mid_r, span);
                float arc_glow = 1.0 - smoothstep(0.5 * sc, 6.0 * sc, d_arc);
                col = mix(col, mix(u_accent_lo, u_accent_hi, 0.4), arc_glow * 0.25 * da);
                float arc_m = aaStroke(d_arc, groove_hw * 0.68);
                col = mix(col, mix(u_accent_lo, u_accent_hi, 0.35), arc_m * da);

                // Raised smooth inner disc
                vec4 inner_disc = vec4(sr.x, sr.y, inner_r, inner_r);
                col = applyRaisedDisc(col, px, inner_disc, inner_r, 0.72, da);
            }
        }
    }

    // Subtle 8-bit dither to prevent gradient banding on smooth porcelain backgrounds
    float dither = (hash12(px + vec2(u_time * 0.13, 0.0)) - 0.5) * 0.004;
    col = clamp(col + dither, 0.0, 1.0);
    fragColor = vec4(col, 1.0);
}
"#;
