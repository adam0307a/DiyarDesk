use crate::ascii_cat_knight::AsciiCatKnightRenderer;
use crate::ascii_lab::AsciiLabRenderer;
use crate::cosmic_eye::CosmicEyeRenderer;
use crate::gl::GlFns;
use crate::lull_focus::LullFocusRenderer;
use crate::state::AppState;
use crate::text::TextRenderer;
use crate::turkish_flag::TurkishFlagRenderer;
use std::collections::{HashMap, HashSet};

pub struct ThemeRenderCtx<'a> {
    pub gl: &'a GlFns,
    pub state: &'a mut AppState,
    pub text: &'a mut TextRenderer,
}

pub trait ThemeRenderer {
    #[allow(dead_code)]
    fn id(&self) -> &'static str;
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>);
    unsafe fn destroy(&mut self, gl: &GlFns);
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ThemeCapabilities {
    pub interactive_mouse: bool,
    pub interactive_keyboard: bool,
    pub uses_text_renderer: bool,
    pub audio_reactive: bool,
    pub icon_reactive: bool,
}

pub struct ThemeDescriptor {
    pub id: &'static str,
    pub aliases: &'static [&'static str],
    pub capabilities: ThemeCapabilities,
    pub create: unsafe fn(&GlFns) -> Result<Box<dyn ThemeRenderer>, String>,
}

impl ThemeDescriptor {
    pub fn matches(&self, theme_id: &str) -> bool {
        let clean = theme_id.trim();
        if self.id.eq_ignore_ascii_case(clean) {
            return true;
        }
        self.aliases.iter().any(|a| a.eq_ignore_ascii_case(clean))
    }
}

pub struct ThemeRegistry {
    descriptors: Vec<ThemeDescriptor>,
    active: HashMap<&'static str, Box<dyn ThemeRenderer>>,
    failed: HashSet<&'static str>,
}

impl ThemeRegistry {
    pub fn new() -> Self {
        Self {
            descriptors: Vec::new(),
            active: HashMap::new(),
            failed: HashSet::new(),
        }
    }

    pub fn with_builtins() -> Self {
        let mut reg = Self::new();
        reg.register(ThemeDescriptor {
            id: "cosmic-eye",
            aliases: &[],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: true,
            },
            create: create_cosmic_eye,
        });
        reg.register(ThemeDescriptor {
            id: "ascii-lab",
            aliases: &[
                "ascii-clownfish",
                "ascii-jellyfish",
                "ascii-shark",
                "ascii-lotus",
            ],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: true,
            },
            create: create_ascii_lab,
        });
        reg.register(ThemeDescriptor {
            id: "ascii-cat-knight",
            aliases: &[],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: true,
            },
            create: create_ascii_cat_knight,
        });
        reg.register(ThemeDescriptor {
            id: "turkish-flag",
            aliases: &[],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: true,
            },
            create: create_turkish_flag,
        });
        reg.register(ThemeDescriptor {
            id: "lull-focus",
            aliases: &[],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: true,
                uses_text_renderer: true,
                audio_reactive: true,
                icon_reactive: true,
            },
            create: create_lull_focus,
        });
        reg
    }

    pub fn register(&mut self, desc: ThemeDescriptor) {
        self.descriptors.push(desc);
    }

    pub fn find(&self, theme_id: &str) -> Option<&ThemeDescriptor> {
        self.descriptors.iter().find(|d| d.matches(theme_id))
    }

    pub fn canonical_id(&self, theme_id: &str) -> Option<&'static str> {
        self.find(theme_id).map(|d| d.id)
    }

    #[allow(dead_code)]
    pub fn descriptor_count(&self) -> usize {
        self.descriptors.len()
    }

    pub fn loaded_count(&self) -> usize {
        self.active.len()
    }

    fn ensure_loaded_with<F>(&mut self, theme_id: &str, loader: F) -> Option<&mut Box<dyn ThemeRenderer>>
    where
        F: FnOnce(unsafe fn(&GlFns) -> Result<Box<dyn ThemeRenderer>, String>) -> Result<Box<dyn ThemeRenderer>, String>,
    {
        let Some((canon_id, factory)) = self.find(theme_id).map(|d| (d.id, d.create)) else {
            return None;
        };
        if !self.active.contains_key(canon_id) {
            if self.failed.contains(canon_id) {
                return None;
            }
            match loader(factory) {
                Ok(renderer) => {
                    self.active.insert(canon_id, renderer);
                }
                Err(err) => {
                    eprintln!("DiyarDeskGl: {canon_id} init failed: {err}");
                    self.failed.insert(canon_id);
                    return None;
                }
            }
        }
        self.active.get_mut(canon_id)
    }

    pub unsafe fn try_render(&mut self, theme_id: &str, ctx: &mut ThemeRenderCtx<'_>) -> bool {
        let gl = ctx.gl;
        let Some(renderer) = self.ensure_loaded_with(theme_id, |factory| factory(gl)) else {
            return false;
        };
        renderer.render(ctx);
        true
    }

    fn evict_except_with<F>(&mut self, keep_theme_id: &str, mut on_evict: F)
    where
        F: FnMut(Box<dyn ThemeRenderer>),
    {
        let keep_canon = self.canonical_id(keep_theme_id);
        let to_remove: Vec<&'static str> = self
            .active
            .keys()
            .copied()
            .filter(|id| Some(*id) != keep_canon)
            .collect();
        for id in to_remove {
            if let Some(renderer) = self.active.remove(id) {
                on_evict(renderer);
            }
        }
    }

    pub unsafe fn evict_except(&mut self, gl: &GlFns, keep_theme_id: &str) {
        self.evict_except_with(keep_theme_id, |mut renderer| renderer.destroy(gl));
    }

    pub unsafe fn destroy_all(&mut self, gl: &GlFns) {
        let keys: Vec<&'static str> = self.active.keys().copied().collect();
        for id in keys {
            if let Some(mut renderer) = self.active.remove(id) {
                renderer.destroy(gl);
            }
        }
    }
}

struct CosmicEyeAdapter(CosmicEyeRenderer);
impl ThemeRenderer for CosmicEyeAdapter {
    fn id(&self) -> &'static str {
        "cosmic-eye"
    }
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>) {
        self.0.render(ctx.gl, ctx.state);
    }
    unsafe fn destroy(&mut self, gl: &GlFns) {
        self.0.destroy(gl);
    }
}
unsafe fn create_cosmic_eye(gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
    Ok(Box::new(CosmicEyeAdapter(CosmicEyeRenderer::new(gl)?)))
}

struct AsciiLabAdapter(AsciiLabRenderer);
impl ThemeRenderer for AsciiLabAdapter {
    fn id(&self) -> &'static str {
        "ascii-lab"
    }
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>) {
        self.0.render(ctx.gl, ctx.state);
    }
    unsafe fn destroy(&mut self, gl: &GlFns) {
        self.0.destroy(gl);
    }
}
unsafe fn create_ascii_lab(gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
    Ok(Box::new(AsciiLabAdapter(AsciiLabRenderer::new(gl)?)))
}

struct AsciiCatKnightAdapter(AsciiCatKnightRenderer);
impl ThemeRenderer for AsciiCatKnightAdapter {
    fn id(&self) -> &'static str {
        "ascii-cat-knight"
    }
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>) {
        self.0.render(ctx.gl, ctx.state);
    }
    unsafe fn destroy(&mut self, gl: &GlFns) {
        self.0.destroy(gl);
    }
}
unsafe fn create_ascii_cat_knight(gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
    Ok(Box::new(AsciiCatKnightAdapter(AsciiCatKnightRenderer::new(
        gl,
    )?)))
}

struct TurkishFlagAdapter(TurkishFlagRenderer);
impl ThemeRenderer for TurkishFlagAdapter {
    fn id(&self) -> &'static str {
        "turkish-flag"
    }
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>) {
        self.0.render(ctx.gl, ctx.state);
    }
    unsafe fn destroy(&mut self, gl: &GlFns) {
        self.0.destroy(gl);
    }
}
unsafe fn create_turkish_flag(gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
    Ok(Box::new(TurkishFlagAdapter(TurkishFlagRenderer::new(gl)?)))
}

struct LullFocusAdapter(LullFocusRenderer);
impl ThemeRenderer for LullFocusAdapter {
    fn id(&self) -> &'static str {
        "lull-focus"
    }
    unsafe fn render(&mut self, ctx: &mut ThemeRenderCtx<'_>) {
        self.0.render(ctx.gl, ctx.state, ctx.text);
    }
    unsafe fn destroy(&mut self, gl: &GlFns) {
        self.0.destroy(gl);
    }
}
unsafe fn create_lull_focus(gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
    Ok(Box::new(LullFocusAdapter(LullFocusRenderer::new(gl)?)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    static MOCK_CREATES: AtomicUsize = AtomicUsize::new(0);
    static MOCK_RENDERS: AtomicUsize = AtomicUsize::new(0);
    static MOCK_DESTROYS: AtomicUsize = AtomicUsize::new(0);
    static FAIL_ATTEMPTS: AtomicUsize = AtomicUsize::new(0);

    struct MockRenderer;
    impl ThemeRenderer for MockRenderer {
        fn id(&self) -> &'static str {
            "mock-ok"
        }
        unsafe fn render(&mut self, _ctx: &mut ThemeRenderCtx<'_>) {
            MOCK_RENDERS.fetch_add(1, Ordering::Relaxed);
        }
        unsafe fn destroy(&mut self, _gl: &GlFns) {
            MOCK_DESTROYS.fetch_add(1, Ordering::Relaxed);
        }
    }
    impl Drop for MockRenderer {
        fn drop(&mut self) {
            MOCK_DESTROYS.fetch_add(1, Ordering::Relaxed);
        }
    }

    unsafe fn mock_create_ok(_gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
        MOCK_CREATES.fetch_add(1, Ordering::Relaxed);
        Ok(Box::new(MockRenderer))
    }

    unsafe fn mock_create_fail(_gl: &GlFns) -> Result<Box<dyn ThemeRenderer>, String> {
        FAIL_ATTEMPTS.fetch_add(1, Ordering::Relaxed);
        Err("simulated init error".to_string())
    }

    #[test]
    fn builtins_lookup_handles_canonical_aliases_and_case() {
        let reg = ThemeRegistry::with_builtins();
        assert_eq!(reg.descriptor_count(), 5);
        assert_eq!(reg.canonical_id("cosmic-eye"), Some("cosmic-eye"));
        assert_eq!(reg.canonical_id("ASCII-CLOWNFISH"), Some("ascii-lab"));
        assert_eq!(reg.canonical_id("ascii-jellyfish"), Some("ascii-lab"));
        assert_eq!(reg.canonical_id("ascii-shark"), Some("ascii-lab"));
        assert_eq!(reg.canonical_id("ascii-lotus"), Some("ascii-lab"));
        assert_eq!(reg.canonical_id("turkish-flag"), Some("turkish-flag"));
        assert_eq!(reg.canonical_id("unknown-theme"), None);

        let lull = reg.find("lull-focus").expect("lull-focus registered");
        assert!(lull.capabilities.uses_text_renderer);
        assert!(lull.capabilities.interactive_keyboard);
    }

    #[test]
    fn registry_lifecycle_lazy_inits_evicts_and_records_failures() {
        MOCK_CREATES.store(0, Ordering::Relaxed);
        MOCK_RENDERS.store(0, Ordering::Relaxed);
        MOCK_DESTROYS.store(0, Ordering::Relaxed);
        FAIL_ATTEMPTS.store(0, Ordering::Relaxed);

        let mut reg = ThemeRegistry::new();
        reg.register(ThemeDescriptor {
            id: "mock-ok",
            aliases: &["mock-alias"],
            capabilities: ThemeCapabilities {
                interactive_mouse: true,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: false,
            },
            create: mock_create_ok,
        });
        reg.register(ThemeDescriptor {
            id: "mock-fail",
            aliases: &[],
            capabilities: ThemeCapabilities {
                interactive_mouse: false,
                interactive_keyboard: false,
                uses_text_renderer: false,
                audio_reactive: false,
                icon_reactive: false,
            },
            create: mock_create_fail,
        });

        let r1 = reg
            .ensure_loaded_with("mock-ok", |f| {
                let _ = f;
                MOCK_CREATES.fetch_add(1, Ordering::Relaxed);
                Ok(Box::new(MockRenderer))
            })
            .expect("mock-ok loaded");
        assert_eq!(r1.id(), "mock-ok");
        MOCK_RENDERS.fetch_add(1, Ordering::Relaxed);

        let r2 = reg
            .ensure_loaded_with("mock-alias", |_f| {
                MOCK_CREATES.fetch_add(1, Ordering::Relaxed);
                Ok(Box::new(MockRenderer))
            })
            .expect("mock-alias reused");
        assert_eq!(r2.id(), "mock-ok");
        MOCK_RENDERS.fetch_add(1, Ordering::Relaxed);

        assert_eq!(MOCK_CREATES.load(Ordering::Relaxed), 1);
        assert_eq!(MOCK_RENDERS.load(Ordering::Relaxed), 2);
        assert_eq!(reg.loaded_count(), 1);

        reg.evict_except_with("mock-alias", drop);
        assert_eq!(reg.loaded_count(), 1);
        assert_eq!(MOCK_DESTROYS.load(Ordering::Relaxed), 0);

        reg.evict_except_with("other-theme", drop);
        assert_eq!(reg.loaded_count(), 0);
        assert_eq!(MOCK_DESTROYS.load(Ordering::Relaxed), 1);

        assert!(reg
            .ensure_loaded_with("mock-fail", |_| {
                FAIL_ATTEMPTS.fetch_add(1, Ordering::Relaxed);
                Err("simulated init error".to_string())
            })
            .is_none());
        assert!(reg
            .ensure_loaded_with("mock-fail", |_| {
                FAIL_ATTEMPTS.fetch_add(1, Ordering::Relaxed);
                Err("simulated init error".to_string())
            })
            .is_none());
        assert_eq!(FAIL_ATTEMPTS.load(Ordering::Relaxed), 1);

        let _ = (mock_create_ok, mock_create_fail);
    }
}
