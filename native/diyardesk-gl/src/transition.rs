//! `swww`-inspired GPU Wallpaper Transition Engine (OpenGL 3.3 Core & GLES 3.0).
//!
//! Captures the outgoing theme into an offscreen FBO (with depth buffer), renders the incoming
//! theme into a second FBO while transitioning, and composites both via an animated GLSL mask
//! (`grow`, `wipe`, `wave`, `outer`, `center`, `fade`). Both FBOs are destroyed immediately upon
//! completion so idle VRAM overhead stays zero.

use crate::gl::*;
use crate::shaders::FULLSCREEN_VERT;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum TransitionKind {
    None,
    Grow,
    Wipe,
    Wave,
    Outer,
    Center,
    Fade,
    Random,
}

impl TransitionKind {
    pub fn from_str(s: &str) -> Self {
        match s.trim().to_ascii_lowercase().as_str() {
            "grow" => Self::Grow,
            "wipe" => Self::Wipe,
            "wave" => Self::Wave,
            "outer" => Self::Outer,
            "center" => Self::Center,
            "fade" | "simple" => Self::Fade,
            "random" | "any" => Self::Random,
            "none" | "off" => Self::None,
            _ => Self::None,
        }
    }

    pub fn resolve_concrete(self, seq: u64) -> Self {
        match self {
            Self::Random => {
                const POOL: [TransitionKind; 5] = [
                    TransitionKind::Grow,
                    TransitionKind::Wipe,
                    TransitionKind::Wave,
                    TransitionKind::Outer,
                    TransitionKind::Center,
                ];
                POOL[(seq as usize) % POOL.len()]
            }
            other => other,
        }
    }

    pub fn as_u32(self) -> u32 {
        match self {
            Self::Fade => 0,
            Self::Grow => 1,
            Self::Wipe => 2,
            Self::Wave => 3,
            Self::Outer => 4,
            Self::Center => 5,
            Self::None | Self::Random => 0,
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub struct TransitionConfig {
    pub kind: TransitionKind,
    pub duration: f32,
    pub angle_deg: f32,
    pub origin: [f32; 2],
    pub dir: i32,
}

impl Default for TransitionConfig {
    fn default() -> Self {
        Self {
            // Keep None by default so headless unit/thumbnail tests render the target theme on frame 1.
            kind: TransitionKind::None,
            duration: 0.72,
            angle_deg: 30.0,
            origin: [0.5, 0.5],
            dir: 1,
        }
    }
}

struct FboDepthTex {
    fbo: GLuint,
    tex: GLuint,
    depth_rb: GLuint,
    w: i32,
    h: i32,
}

impl FboDepthTex {
    fn empty() -> Self {
        Self { fbo: 0, tex: 0, depth_rb: 0, w: 0, h: 0 }
    }

    unsafe fn ensure(&mut self, gl: &GlFns, w: i32, h: i32) -> bool {
        let w = w.max(16);
        let h = h.max(16);
        if self.fbo != 0 && self.w == w && self.h == h {
            return true;
        }
        self.destroy(gl);

        (gl.GenFramebuffers)(1, &mut self.fbo);
        (gl.GenTextures)(1, &mut self.tex);
        (gl.BindTexture)(GL_TEXTURE_2D, self.tex);
        (gl.TexImage2D)(
            GL_TEXTURE_2D,
            0,
            GL_RGBA8 as GLint,
            w,
            h,
            0,
            GL_RGBA,
            GL_UNSIGNED_BYTE,
            std::ptr::null(),
        );
        (gl.TexParameteri)(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        (gl.TexParameteri)(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        (gl.TexParameteri)(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        (gl.TexParameteri)(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

        (gl.GenRenderbuffers)(1, &mut self.depth_rb);
        (gl.BindRenderbuffer)(GL_RENDERBUFFER, self.depth_rb);
        (gl.RenderbufferStorage)(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, w, h);

        (gl.BindFramebuffer)(GL_FRAMEBUFFER, self.fbo);
        (gl.FramebufferTexture2D)(
            GL_FRAMEBUFFER,
            GL_COLOR_ATTACHMENT0,
            GL_TEXTURE_2D,
            self.tex,
            0,
        );
        (gl.FramebufferRenderbuffer)(
            GL_FRAMEBUFFER,
            GL_DEPTH_ATTACHMENT,
            GL_RENDERBUFFER,
            self.depth_rb,
        );
        let status = (gl.CheckFramebufferStatus)(GL_FRAMEBUFFER);
        (gl.BindFramebuffer)(GL_FRAMEBUFFER, 0);
        (gl.BindTexture)(GL_TEXTURE_2D, 0);
        (gl.BindRenderbuffer)(GL_RENDERBUFFER, 0);

        if status != GL_FRAMEBUFFER_COMPLETE {
            self.destroy(gl);
            return false;
        }
        self.w = w;
        self.h = h;
        true
    }

    unsafe fn destroy(&mut self, gl: &GlFns) {
        if self.depth_rb != 0 {
            (gl.DeleteRenderbuffers)(1, &self.depth_rb);
            self.depth_rb = 0;
        }
        if self.tex != 0 {
            (gl.DeleteTextures)(1, &self.tex);
            self.tex = 0;
        }
        if self.fbo != 0 {
            (gl.DeleteFramebuffers)(1, &self.fbo);
            self.fbo = 0;
        }
        self.w = 0;
        self.h = 0;
    }
}

pub const TRANSITION_FRAG: &str = r#"#version 330 core
in vec2 v_uv;
out vec4 fragColor;

uniform sampler2D u_old;
uniform sampler2D u_new;
uniform vec2 u_res;
uniform float u_progress;
uniform int u_mode;
uniform float u_angle;
uniform vec2 u_origin;
uniform float u_dir;

float ease_cubic_in_out(float t) {
    return t < 0.5
        ? 4.0 * t * t * t
        : 1.0 - pow(-2.0 * t + 2.0, 3.0) * 0.5;
}

float max_corner_dist(vec2 orig, float aspect) {
    float d0 = length((vec2(0.0, 0.0) - orig) * vec2(aspect, 1.0));
    float d1 = length((vec2(1.0, 0.0) - orig) * vec2(aspect, 1.0));
    float d2 = length((vec2(0.0, 1.0) - orig) * vec2(aspect, 1.0));
    float d3 = length((vec2(1.0, 1.0) - orig) * vec2(aspect, 1.0));
    return max(max(d0, d1), max(d2, d3));
}

void main() {
    vec2 uv = clamp(v_uv, vec2(0.0), vec2(1.0));
    float t = clamp(u_progress, 0.0, 1.0);
    float e = ease_cubic_in_out(t);
    float aspect = max(u_res.x, 1.0) / max(u_res.y, 1.0);
    float dir = (u_dir < -0.5) ? -1.0 : ((u_dir > 0.5) ? 1.0 : 0.0);

    vec3 old_col = texture(u_old, uv).rgb;
    vec3 new_col = texture(u_new, uv).rgb;
    if (u_mode == 0) {
        // Fade with subtle zoom-in on incoming wallpaper
        vec2 zoomed = (uv - vec2(0.5)) / (1.0 + 0.015 * (1.0 - e)) + vec2(0.5);
        new_col = texture(u_new, clamp(zoomed, vec2(0.0), vec2(1.0))).rgb;
        fragColor = vec4(mix(old_col, new_col, e), 1.0);
        return;
    }

    float mask = e;
    float frontier = 0.0;
    float env = sin(t * 3.14159265);

    if (u_mode == 1) {
        // Grow (signature swww expanding circle)
        vec2 orig = clamp(u_origin + vec2(dir * 0.12, 0.0), vec2(0.05), vec2(0.95));
        float dist = length((uv - orig) * vec2(aspect, 1.0));
        float max_r = max_corner_dist(orig, aspect) + 0.08;
        float feather = 0.045;
        float edge = e * (max_r + feather) - feather * 0.5;
        mask = 1.0 - smoothstep(edge - feather, edge + feather, dist);
        frontier = exp(-pow((dist - edge) / 0.022, 2.0)) * env;
    } else if (u_mode == 2) {
        // Wipe (directional angled sweep; reverses when u_dir < 0)
        float ang = u_angle + (dir < 0.0 ? 3.14159265 : 0.0);
        vec2 n = vec2(cos(ang), sin(ang));
        float p00 = dot(vec2(0.0, 0.0), n);
        float p10 = dot(vec2(1.0, 0.0), n);
        float p01 = dot(vec2(0.0, 1.0), n);
        float p11 = dot(vec2(1.0, 1.0), n);
        float pmin = min(min(p00, p10), min(p01, p11));
        float pmax = max(max(p00, p10), max(p01, p11));
        float coord = (dot(uv, n) - pmin) / max(pmax - pmin, 0.0001);
        float feather = 0.05;
        float edge = e * (1.0 + 2.0 * feather) - feather;
        mask = 1.0 - smoothstep(edge - feather, edge + feather, coord);
        frontier = exp(-pow((coord - edge) / 0.018, 2.0)) * env;
    } else if (u_mode == 3) {
        // Wave (multi-harmonic liquid wave front)
        float sweep_x = (dir < 0.0) ? (1.0 - uv.x) : uv.x;
        float perp = uv.y;
        float wave = sin(perp * 11.0 + e * 6.2831853) * 0.032
                   + sin(perp * 23.0 - e * 4.5) * 0.014;
        float coord = sweep_x + wave * env;
        float feather = 0.048;
        float edge = e * (1.0 + 2.0 * feather + 0.08) - feather - 0.04;
        mask = 1.0 - smoothstep(edge - feather, edge + feather, coord);
        frontier = exp(-pow((coord - edge) / 0.020, 2.0)) * env;
    } else if (u_mode == 4) {
        // Outer (closing circular iris from screen perimeter toward origin)
        vec2 orig = clamp(u_origin, vec2(0.05), vec2(0.95));
        float dist = length((uv - orig) * vec2(aspect, 1.0));
        float max_r = max_corner_dist(orig, aspect) + 0.08;
        float feather = 0.048;
        float edge = (1.0 - e) * (max_r + feather) - feather * 0.5;
        mask = smoothstep(edge - feather, edge + feather, dist);
        frontier = exp(-pow((dist - edge) / 0.022, 2.0)) * env;
    } else {
        // Center (rounded rhombus / geometric bloom)
        vec2 orig = clamp(u_origin + vec2(dir * 0.08, 0.0), vec2(0.05), vec2(0.95));
        vec2 d = abs((uv - orig) * vec2(aspect, 1.0));
        float dist = pow(pow(d.x, 1.35) + pow(d.y, 1.35), 1.0 / 1.35);
        vec2 m0 = abs((vec2(0.0, 0.0) - orig) * vec2(aspect, 1.0));
        vec2 m1 = abs((vec2(1.0, 0.0) - orig) * vec2(aspect, 1.0));
        vec2 m2 = abs((vec2(0.0, 1.0) - orig) * vec2(aspect, 1.0));
        vec2 m3 = abs((vec2(1.0, 1.0) - orig) * vec2(aspect, 1.0));
        float r0 = pow(pow(m0.x, 1.35) + pow(m0.y, 1.35), 1.0 / 1.35);
        float r1 = pow(pow(m1.x, 1.35) + pow(m1.y, 1.35), 1.0 / 1.35);
        float r2 = pow(pow(m2.x, 1.35) + pow(m2.y, 1.35), 1.0 / 1.35);
        float r3 = pow(pow(m3.x, 1.35) + pow(m3.y, 1.35), 1.0 / 1.35);
        float max_r = max(max(r0, r1), max(r2, r3)) + 0.08;
        float feather = 0.045;
        float edge = e * (max_r + feather) - feather * 0.5;
        mask = 1.0 - smoothstep(edge - feather, edge + feather, dist);
        frontier = exp(-pow((dist - edge) / 0.022, 2.0)) * env;
    }

    vec3 col = mix(old_col, new_col, clamp(mask, 0.0, 1.0));
    col += vec3(0.75, 0.92, 1.0) * (frontier * 0.26);
    fragColor = vec4(clamp(col, 0.0, 1.0), 1.0);
}
"#;

pub struct TransitionPass {
    prog: GLuint,
    old_fbo: FboDepthTex,
    new_fbo: FboDepthTex,
    active: bool,
    pub has_new_frame: bool,
    kind: TransitionKind,
    elapsed: f32,
    duration: f32,
    angle_deg: f32,
    origin: [f32; 2],
    dir: i32,
}

impl TransitionPass {
    pub unsafe fn new(gl: &GlFns) -> Result<Self, String> {
        let prog = gl.compile_program(FULLSCREEN_VERT, TRANSITION_FRAG)?;
        Ok(Self {
            prog,
            old_fbo: FboDepthTex::empty(),
            new_fbo: FboDepthTex::empty(),
            active: false,
            has_new_frame: false,
            kind: TransitionKind::None,
            elapsed: 0.0,
            duration: 0.72,
            angle_deg: 30.0,
            origin: [0.5, 0.5],
            dir: 1,
        })
    }

    pub unsafe fn destroy(&mut self, gl: &GlFns) {
        self.old_fbo.destroy(gl);
        self.new_fbo.destroy(gl);
        if self.prog != 0 {
            (gl.DeleteProgram)(self.prog);
            self.prog = 0;
        }
        self.active = false;
        self.has_new_frame = false;
    }

    pub fn is_active(&self) -> bool {
        self.active
    }

    pub fn progress(&self) -> f32 {
        if self.duration <= 0.001 {
            1.0
        } else {
            (self.elapsed / self.duration).clamp(0.0, 1.0)
        }
    }

    pub fn dims_match(&self, w: i32, h: i32) -> bool {
        let w = w.max(16);
        let h = h.max(16);
        self.old_fbo.fbo != 0
            && self.new_fbo.fbo != 0
            && self.old_fbo.w == w
            && self.old_fbo.h == h
            && self.new_fbo.w == w
            && self.new_fbo.h == h
    }

    pub unsafe fn ensure_fbos(&mut self, gl: &GlFns, w: i32, h: i32) -> bool {
        self.old_fbo.ensure(gl, w, h) && self.new_fbo.ensure(gl, w, h)
    }

    pub fn old_fbo_id(&self) -> GLuint {
        self.old_fbo.fbo
    }

    pub fn new_fbo_id(&self) -> GLuint {
        self.new_fbo.fbo
    }

    pub fn begin(&mut self, kind: TransitionKind, cfg: TransitionConfig) {
        self.kind = kind;
        self.elapsed = 0.0;
        self.duration = cfg.duration.clamp(0.15, 2.5);
        self.angle_deg = cfg.angle_deg;
        self.origin = [
            cfg.origin[0].clamp(0.0, 1.0),
            cfg.origin[1].clamp(0.0, 1.0),
        ];
        self.dir = cfg.dir.clamp(-1, 1);
        self.active = kind != TransitionKind::None;
        self.has_new_frame = false;
    }

    pub fn swap_buffers_for_retrigger(&mut self) {
        std::mem::swap(&mut self.old_fbo, &mut self.new_fbo);
        self.has_new_frame = false;
    }

    pub fn mark_new_frame_ready(&mut self) {
        self.has_new_frame = true;
    }

    pub unsafe fn composite(&self, gl: &GlFns, dummy_vao: GLuint, pw: i32, ph: i32) {
        if !self.active || self.prog == 0 || self.old_fbo.tex == 0 || self.new_fbo.tex == 0 {
            return;
        }
        (gl.BindFramebuffer)(GL_FRAMEBUFFER, 0);
        (gl.Viewport)(0, 0, pw.max(16), ph.max(16));
        (gl.Disable)(GL_SCISSOR_TEST);
        (gl.Disable)(GL_DEPTH_TEST);
        (gl.Disable)(GL_CULL_FACE);
        (gl.Disable)(GL_BLEND);
        (gl.DepthMask)(GL_TRUE);

        (gl.UseProgram)(self.prog);
        (gl.ActiveTexture)(GL_TEXTURE0);
        (gl.BindTexture)(GL_TEXTURE_2D, self.old_fbo.tex);
        (gl.Uniform1i)(gl.uniform_loc(self.prog, "u_old"), 0);

        (gl.ActiveTexture)(GL_TEXTURE1);
        (gl.BindTexture)(GL_TEXTURE_2D, self.new_fbo.tex);
        (gl.Uniform1i)(gl.uniform_loc(self.prog, "u_new"), 1);

        (gl.Uniform2f)(gl.uniform_loc(self.prog, "u_res"), pw as f32, ph as f32);
        (gl.Uniform1f)(gl.uniform_loc(self.prog, "u_progress"), self.progress());
        (gl.Uniform1i)(gl.uniform_loc(self.prog, "u_mode"), self.kind.as_u32() as GLint);
        (gl.Uniform1f)(gl.uniform_loc(self.prog, "u_angle"), self.angle_deg.to_radians());
        (gl.Uniform2f)(gl.uniform_loc(self.prog, "u_origin"), self.origin[0], self.origin[1]);
        (gl.Uniform1f)(gl.uniform_loc(self.prog, "u_dir"), self.dir as f32);

        (gl.BindVertexArray)(dummy_vao);
        (gl.DrawArrays)(GL_TRIANGLES, 0, 3);
        (gl.BindVertexArray)(0);

        (gl.ActiveTexture)(GL_TEXTURE1);
        (gl.BindTexture)(GL_TEXTURE_2D, 0);
        (gl.ActiveTexture)(GL_TEXTURE0);
        (gl.BindTexture)(GL_TEXTURE_2D, 0);
        (gl.UseProgram)(0);
    }

    pub unsafe fn advance_and_maybe_finish(&mut self, gl: &GlFns, dt: f32) {
        if !self.active {
            return;
        }
        self.elapsed += dt.max(0.0);
        if self.elapsed >= self.duration {
            self.old_fbo.destroy(gl);
            self.new_fbo.destroy(gl);
            self.active = false;
            self.has_new_frame = false;
        }
    }

    pub unsafe fn cancel(&mut self, gl: &GlFns) {
        self.old_fbo.destroy(gl);
        self.new_fbo.destroy(gl);
        self.active = false;
        self.has_new_frame = false;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_transition_kinds() {
        assert_eq!(TransitionKind::from_str("grow"), TransitionKind::Grow);
        assert_eq!(TransitionKind::from_str("GROW"), TransitionKind::Grow);
        assert_eq!(TransitionKind::from_str("wipe"), TransitionKind::Wipe);
        assert_eq!(TransitionKind::from_str("wave"), TransitionKind::Wave);
        assert_eq!(TransitionKind::from_str("outer"), TransitionKind::Outer);
        assert_eq!(TransitionKind::from_str("center"), TransitionKind::Center);
        assert_eq!(TransitionKind::from_str("fade"), TransitionKind::Fade);
        assert_eq!(TransitionKind::from_str("simple"), TransitionKind::Fade);
        assert_eq!(TransitionKind::from_str("random"), TransitionKind::Random);
        assert_eq!(TransitionKind::from_str("any"), TransitionKind::Random);
        assert_eq!(TransitionKind::from_str("none"), TransitionKind::None);
        assert_eq!(TransitionKind::from_str("off"), TransitionKind::None);
        assert_eq!(TransitionKind::from_str("unknown"), TransitionKind::None);
    }

    #[test]
    fn random_cycle_deterministic() {
        let mut seen = Vec::new();
        for seq in 0u64..10 {
            let k = TransitionKind::Random.resolve_concrete(seq);
            assert_ne!(k, TransitionKind::None);
            assert_ne!(k, TransitionKind::Random);
            if seq < 5 {
                seen.push(k);
            } else {
                assert_eq!(k, seen[(seq - 5) as usize]);
            }
        }
        assert_eq!(seen.len(), 5);
        assert!(seen.contains(&TransitionKind::Grow));
        assert!(seen.contains(&TransitionKind::Wipe));
        assert!(seen.contains(&TransitionKind::Wave));
        assert!(seen.contains(&TransitionKind::Outer));
        assert!(seen.contains(&TransitionKind::Center));
    }
}
