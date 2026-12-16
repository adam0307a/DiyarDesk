use crate::state::Rect;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum HitTarget {
    MorphBtn = 1,
    SessionPill = 2,
    BlockBellBtn = 3,
    BlockAmbBtn = 4,
    TimerDial = 5,
    SoundArt = 6,
    MediaPrev = 7,
    MediaPlay = 8,
    FocusPill = 9,
    PlusBtn = 10,
    AmbienceSlot = 11,
    BreatheCard = 12,
    DndCard = 13,
    StreakCard = 14,
}

impl HitTarget {
    pub fn as_id(self) -> i32 {
        self as i32
    }
}

#[derive(Clone, Copy, Default, Debug)]
pub struct CardGeom {
    pub cx: f32,
    pub cy: f32,
    pub hx: f32,
    pub hy: f32,
    pub r: f32,
}

impl CardGeom {
    pub fn from_rect(rect: Rect, r: f32) -> Self {
        Self {
            cx: rect.x + rect.w * 0.5,
            cy: rect.y + rect.h * 0.5,
            hx: rect.w * 0.5,
            hy: rect.h * 0.5,
            r: r.min(rect.w * 0.5).min(rect.h * 0.5),
        }
    }
}

#[derive(Clone, Copy)]
pub struct LullLayout {
    pub scale: f32,
    pub card_count: usize,
    pub cards: [CardGeom; 7],
    pub card_rects: [Rect; 7],

    // Hero card sub-regions
    pub btn_morph: Rect,
    pub pill_session: Rect,
    pub block_well: Rect,
    pub btn_bell: Rect,
    pub btn_amb_preset: Rect,
    pub timer_dial: Rect,
    pub sound_art: Rect,
    pub media_pill: Rect,
    pub btn_media_prev: Rect,
    pub btn_media_play: Rect,

    // Secondary card sub-regions
    pub ambience_slot: Rect,
    pub breathe_well: Rect,
    pub dnd_track: Rect,
    pub streak_ring: Rect,

    // Cluster centroid for liquid morph
    pub cluster_cx: f32,
    pub cluster_cy: f32,
}

impl Default for LullLayout {
    fn default() -> Self {
        Self {
            scale: 1.0,
            card_count: 7,
            cards: [CardGeom::default(); 7],
            card_rects: [Rect::default(); 7],
            btn_morph: Rect::default(),
            pill_session: Rect::default(),
            block_well: Rect::default(),
            btn_bell: Rect::default(),
            btn_amb_preset: Rect::default(),
            timer_dial: Rect::default(),
            sound_art: Rect::default(),
            media_pill: Rect::default(),
            btn_media_prev: Rect::default(),
            btn_media_play: Rect::default(),
            ambience_slot: Rect::default(),
            breathe_well: Rect::default(),
            dnd_track: Rect::default(),
            streak_ring: Rect::default(),
            cluster_cx: 640.0,
            cluster_cy: 360.0,
        }
    }
}

fn lerp(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}

fn smoothstep(edge0: f32, edge1: f32, x: f32) -> f32 {
    let t = ((x - edge0) / (edge1 - edge0).max(1e-5)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

fn ease_out_back_soft(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    let c1 = 0.85;
    let c3 = c1 + 1.0;
    let u = t - 1.0;
    1.0 + c3 * u * u * u + c1 * u * u
}

fn compute_safe_region(
    w: f32,
    h: f32,
    layout_mode: usize,
    adaptive: bool,
    icons: &[Rect],
    icons_visible: bool,
) -> (f32, f32, f32, f32) {
    let pad = 28.0f32;
    let mut min_x = pad;
    let mut max_x = (w - pad).max(pad + 64.0);
    let min_y = pad;
    let max_y = (h - 56.0).max(pad + 64.0);

    if adaptive && icons_visible && !icons.is_empty() && layout_mode != 2 {
        let mut left_count = 0usize;
        let mut right_count = 0usize;
        let mut max_left_edge = 0.0f32;
        let mut min_right_edge = w;

        for r in icons {
            if r.w <= 1.0 || r.h <= 1.0 {
                continue;
            }
            let cx = r.x + r.w * 0.5;
            if cx < w * 0.45 {
                left_count += 1;
                max_left_edge = max_left_edge.max(r.x + r.w);
            } else if cx > w * 0.55 {
                right_count += 1;
                min_right_edge = min_right_edge.min(r.x);
            }
        }

        let total = icons.len();
        if left_count > 0 && right_count == 0 && (left_count * 2 >= total || max_left_edge < w * 0.42) {
            let candidate_min = (max_left_edge + 28.0).min(w * 0.42);
            if max_x - candidate_min >= 340.0 {
                min_x = min_x.max(candidate_min);
            }
        } else if right_count > 0 && left_count == 0 && (right_count * 2 >= total || min_right_edge > w * 0.58) {
            let candidate_max = (min_right_edge - 28.0).max(w * 0.58);
            if candidate_max - min_x >= 340.0 {
                max_x = max_x.min(candidate_max);
            }
        }
    }

    (min_x, min_y, max_x, max_y)
}

pub fn compute_layout(
    w_css: f32,
    h_css: f32,
    layout_mode: usize,
    widget_scale: f32,
    adaptive: bool,
    icons: &[Rect],
    icons_visible: bool,
) -> LullLayout {
    let w = w_css.max(320.0);
    let h = h_css.max(240.0);
    let ws = widget_scale.clamp(0.75, 1.35);

    // Auto-fallback from desktop bento to classic vertical stack on portrait displays
    let eff_mode = if layout_mode == 0 && w < h * 0.94 {
        1
    } else {
        layout_mode.min(3)
    };

    let (safe_x0, safe_y0, safe_x1, safe_y1) =
        compute_safe_region(w, h, eff_mode, adaptive, icons, icons_visible);
    let avail_w = (safe_x1 - safe_x0).max(240.0);
    let avail_h = (safe_y1 - safe_y0).max(220.0);

    let (log_w, log_h, base_scale) = match eff_mode {
        0 => {
            // Bento 2-column desktop layout
            let lw = 726.0f32;
            let lh = 336.0f32;
            let fit = (avail_w / (lw + 32.0)).min(avail_h / (lh + 44.0));
            (lw, lh, fit.clamp(0.62, 1.42) * ws)
        }
        1 | 2 => {
            // Classic vertical stack / right dock
            let lw = 344.0f32;
            let lh = 620.0f32;
            let fit = (avail_w / (lw + 28.0)).min(avail_h / (lh + 28.0));
            (lw, lh, fit.clamp(0.54, 1.26) * ws)
        }
        _ => {
            // Minimal: Hero + Focus row
            let lw = 380.0f32;
            let lh = 416.0f32;
            let fit = (avail_w / (lw + 28.0)).min(avail_h / (lh + 28.0));
            (lw, lh, fit.clamp(0.62, 1.38) * ws)
        }
    };

    // Ensure scaled cluster fits inside available dimensions
    let max_fit_scale = (avail_w / log_w).min(avail_h / log_h).max(0.45);
    let sc = base_scale.min(max_fit_scale);

    let total_w = log_w * sc;
    let total_h = log_h * sc;

    let origin_x = if eff_mode == 2 {
        (w - total_w - 36.0 * sc).max(safe_x0)
    } else {
        safe_x0 + (avail_w - total_w) * 0.5
    };
    let origin_y = safe_y0 + (avail_h - total_h) * 0.5;

    let rect_s = |lx: f32, ly: f32, lw: f32, lh: f32| Rect {
        x: origin_x + lx * sc,
        y: origin_y + ly * sc,
        w: lw * sc,
        h: lh * sc,
    };

    let mut card_rects = [Rect::default(); 7];
    let mut card_radii = [28.0 * sc; 7];
    let card_count: usize;

    match eff_mode {
        0 => {
            card_count = 7;
            // [0] Hero card (left column)
            card_rects[0] = rect_s(0.0, 0.0, 360.0, 336.0);
            card_radii[0] = 34.0 * sc;

            // Right column starts at lx = 382 (gap 22)
            // [1] Focus CTA pill + [2] Circular + button
            card_rects[1] = rect_s(382.0, 0.0, 268.0, 62.0);
            card_radii[1] = 31.0 * sc;
            card_rects[2] = rect_s(664.0, 0.0, 62.0, 62.0);
            card_radii[2] = 31.0 * sc;

            // Bottom row starts at ly = 80 (gap 18), height 256
            // [3] Ambience vertical pill
            card_rects[3] = rect_s(382.0, 80.0, 98.0, 256.0);
            card_radii[3] = 44.0 * sc;
            // [4] Breathe vertical pill
            card_rects[4] = rect_s(494.0, 80.0, 112.0, 256.0);
            card_radii[4] = 44.0 * sc;
            // [5] Do not disturb (top right mini-card)
            card_rects[5] = rect_s(620.0, 80.0, 106.0, 121.0);
            card_radii[5] = 28.0 * sc;
            // [6] Day streak (bottom right mini-card)
            card_rects[6] = rect_s(620.0, 215.0, 106.0, 121.0);
            card_radii[6] = 28.0 * sc;
        }
        1 | 2 => {
            card_count = 7;
            // Classic vertical video column (344 x 620)
            card_rects[0] = rect_s(0.0, 0.0, 344.0, 314.0);
            card_radii[0] = 34.0 * sc;

            card_rects[1] = rect_s(0.0, 330.0, 274.0, 56.0);
            card_radii[1] = 28.0 * sc;
            card_rects[2] = rect_s(288.0, 330.0, 56.0, 56.0);
            card_radii[2] = 28.0 * sc;

            card_rects[3] = rect_s(0.0, 402.0, 98.0, 218.0);
            card_radii[3] = 44.0 * sc;
            card_rects[4] = rect_s(112.0, 402.0, 114.0, 218.0);
            card_radii[4] = 44.0 * sc;
            card_rects[5] = rect_s(240.0, 402.0, 104.0, 102.0);
            card_radii[5] = 26.0 * sc;
            card_rects[6] = rect_s(240.0, 518.0, 104.0, 102.0);
            card_radii[6] = 26.0 * sc;
        }
        _ => {
            card_count = 3;
            card_rects[0] = rect_s(0.0, 0.0, 380.0, 336.0);
            card_radii[0] = 34.0 * sc;
            card_rects[1] = rect_s(0.0, 354.0, 306.0, 62.0);
            card_radii[1] = 31.0 * sc;
            card_rects[2] = rect_s(318.0, 354.0, 62.0, 62.0);
            card_radii[2] = 31.0 * sc;
        }
    }

    let mut cards = [CardGeom::default(); 7];
    for i in 0..7 {
        cards[i] = CardGeom::from_rect(card_rects[i], card_radii[i]);
    }

    // ---- Hero card sub-elements (relative to card_rects[0]) ----
    let hr = card_rects[0];
    let hx_s = hr.w / 344.0;
    let hy_s = hr.h / 314.0;
    let hs = hx_s.min(hy_s);
    let hrect = |rx: f32, ry: f32, rw: f32, rh: f32| Rect {
        x: hr.x + rx * hx_s,
        y: hr.y + ry * hy_s,
        w: rw * hs,
        h: rh * hs,
    };

    let btn_morph = hrect(266.0, 22.0, 26.0, 26.0);
    let pill_session = hrect(298.0, 22.0, 26.0, 26.0);
    let block_well = Rect {
        x: hr.x + 20.0 * hx_s,
        y: hr.y + 82.0 * hy_s,
        w: hr.w - 40.0 * hx_s,
        h: 50.0 * hy_s,
    };
    let btn_d = 34.0 * hs;
    let btn_y = block_well.y + (block_well.h - btn_d) * 0.5;
    let btn_amb_preset = Rect {
        x: block_well.x + block_well.w - 8.0 * hs - btn_d,
        y: btn_y,
        w: btn_d,
        h: btn_d,
    };
    let btn_bell = Rect {
        x: btn_amb_preset.x - 8.0 * hs - btn_d,
        y: btn_y,
        w: btn_d,
        h: btn_d,
    };

    let dial_d = 144.0 * hs;
    let timer_dial = Rect {
        x: hr.x + 20.0 * hx_s,
        y: hr.y + 150.0 * hy_s,
        w: dial_d,
        h: dial_d,
    };

    let art_s = 104.0 * hs;
    let sound_art = Rect {
        x: hr.x + hr.w - 22.0 * hx_s - art_s,
        y: hr.y + 148.0 * hy_s,
        w: art_s,
        h: art_s,
    };

    let media_w = 88.0 * hs;
    let media_h = 28.0 * hs;
    let media_pill = Rect {
        x: sound_art.x + (sound_art.w - media_w) * 0.5,
        y: sound_art.y + sound_art.h + 22.0 * hy_s,
        w: media_w,
        h: media_h,
    };
    let btn_media_prev = Rect {
        x: media_pill.x,
        y: media_pill.y,
        w: media_pill.w * 0.48,
        h: media_pill.h,
    };
    let btn_media_play = Rect {
        x: media_pill.x + media_pill.w * 0.48,
        y: media_pill.y,
        w: media_pill.w * 0.52,
        h: media_pill.h,
    };

    // ---- Secondary card sub-elements ----
    let ar = card_rects[3];
    let slot_w = (ar.w * 0.34).max(20.0);
    let slot_top = ar.y + ar.h * 0.35;
    let slot_bot = ar.y + ar.h - 20.0 * sc;
    let ambience_slot = Rect {
        x: ar.x + (ar.w - slot_w) * 0.5,
        y: slot_top,
        w: slot_w,
        h: (slot_bot - slot_top).max(40.0),
    };

    let br = card_rects[4];
    let well_d = (br.w * 0.62).max(28.0);
    let breathe_well = Rect {
        x: br.x + (br.w - well_d) * 0.5,
        y: br.y + br.h * 0.49 - well_d * 0.5,
        w: well_d,
        h: well_d,
    };

    let dr = card_rects[5];
    let track_w = (dr.w * 0.64).max(36.0);
    let track_h = (dr.h * 0.28).max(20.0);
    let dnd_track = Rect {
        x: dr.x + (dr.w - track_w) * 0.5,
        y: dr.y + dr.h * 0.58,
        w: track_w,
        h: track_h,
    };

    let sr = card_rects[6];
    let ring_d = (sr.w.min(sr.h) * 0.54).max(30.0);
    let streak_ring = Rect {
        x: sr.x + (sr.w - ring_d) * 0.5,
        y: sr.y + sr.h * 0.41 - ring_d * 0.5,
        w: ring_d,
        h: ring_d,
    };

    LullLayout {
        scale: sc,
        card_count,
        cards,
        card_rects,
        btn_morph,
        pill_session,
        block_well,
        btn_bell,
        btn_amb_preset,
        timer_dial,
        sound_art,
        media_pill,
        btn_media_prev,
        btn_media_play,
        ambience_slot,
        breathe_well,
        dnd_track,
        streak_ring,
        cluster_cx: origin_x + total_w * 0.5,
        cluster_cy: origin_y + total_h * 0.5,
    }
}

/// Computes liquid morph card positions, metaball smooth-min radius `k_goo`,
/// and interior detail alpha from `morph_t` in `[0.0, 1.0]`.
pub fn morph_cards(layout: &LullLayout, morph_t: f32) -> ([CardGeom; 7], f32, f32) {
    let t = morph_t.clamp(0.0, 1.0);
    if t >= 0.999 {
        return (layout.cards, 0.0, 1.0);
    }

    let sc = layout.scale;
    // Initial cohesive liquid porcelain droplet before splitting apart
    let hero = layout.cards[0];
    let origin = CardGeom {
        cx: layout.cluster_cx,
        cy: layout.cluster_cy,
        hx: (hero.hx * 0.62).max(90.0 * sc),
        hy: (hero.hy * 0.62).max(86.0 * sc),
        r: 42.0 * sc,
    };

    // Staggered budding windows matching the liquid split choreography
    let windows: [(f32, f32); 7] = [
        (0.00, 0.62), // Hero opens first
        (0.14, 0.72), // Focus pill melts down/right
        (0.20, 0.76), // Plus droplet pinches off
        (0.26, 0.82), // Ambience column
        (0.30, 0.84), // Breathe column
        (0.34, 0.86), // DND mini card
        (0.38, 0.88), // Streak mini card
    ];

    let mut out = [CardGeom::default(); 7];
    for i in 0..layout.card_count.min(7) {
        let (t0, t1) = windows[i];
        let u = ((t - t0) / (t1 - t0).max(1e-4)).clamp(0.0, 1.0);
        let p = ease_out_back_soft(u);
        let target = layout.cards[i];

        // During early budding, cards stretch along the vector from cluster center
        let mut sx = lerp(origin.hx * 0.45, target.hx, p.clamp(0.0, 1.12));
        let mut sy = lerp(origin.hy * 0.45, target.hy, p.clamp(0.0, 1.12));
        if i == 0 {
            sx = lerp(origin.hx, target.hx, p);
            sy = lerp(origin.hy, target.hy, p);
        }

        out[i] = CardGeom {
            cx: lerp(origin.cx, target.cx, p),
            cy: lerp(origin.cy, target.cy, p),
            hx: sx.max(12.0 * sc),
            hy: sy.max(12.0 * sc),
            r: lerp(origin.r, target.r, u).min(sx).min(sy),
        };
    }

    // Gooey bridge radius peaks during the pinch/split phase and cleanly vanishes once settled
    let rise = smoothstep(0.08, 0.36, t);
    let fall = 1.0 - smoothstep(0.56, 0.86, t);
    let k_goo = 34.0 * sc * rise * fall;

    let detail_alpha = smoothstep(0.68, 0.96, t);
    (out, k_goo, detail_alpha)
}

pub fn hit_test(layout: &LullLayout, x: f32, y: f32, morph_t: f32) -> Option<HitTarget> {
    if morph_t < 0.78 {
        return None;
    }

    if layout.btn_morph.contains(x, y) {
        return Some(HitTarget::MorphBtn);
    }
    if layout.pill_session.contains(x, y) {
        return Some(HitTarget::SessionPill);
    }
    if layout.btn_bell.contains(x, y) {
        return Some(HitTarget::BlockBellBtn);
    }
    if layout.btn_amb_preset.contains(x, y) {
        return Some(HitTarget::BlockAmbBtn);
    }
    if layout.timer_dial.contains(x, y) {
        return Some(HitTarget::TimerDial);
    }
    if layout.btn_media_prev.contains(x, y) {
        return Some(HitTarget::MediaPrev);
    }
    if layout.btn_media_play.contains(x, y) {
        return Some(HitTarget::MediaPlay);
    }
    if layout.sound_art.contains(x, y) {
        return Some(HitTarget::SoundArt);
    }
    if layout.card_rects[1].contains(x, y) {
        return Some(HitTarget::FocusPill);
    }
    if layout.card_rects[2].contains(x, y) {
        return Some(HitTarget::PlusBtn);
    }

    if layout.card_count > 3 {
        if layout.ambience_slot.contains(x, y) || layout.card_rects[3].contains(x, y) {
            return Some(HitTarget::AmbienceSlot);
        }
        if layout.card_rects[4].contains(x, y) {
            return Some(HitTarget::BreatheCard);
        }
        if layout.card_rects[5].contains(x, y) {
            return Some(HitTarget::DndCard);
        }
        if layout.card_rects[6].contains(x, y) {
            return Some(HitTarget::StreakCard);
        }
    }

    None
}
