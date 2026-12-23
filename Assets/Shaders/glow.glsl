// How brightly a surface shines in its own colour, in the 8 bits of the albedo target's alpha: 1 is not at all.
const float GLOW_MOST = 64.0;
float GlowCode(float glow) { return 1.0 - sqrt(clamp(glow / GLOW_MOST, 0.0, 1.0)); }
float GlowOf(float code) { float g = 1.0 - code; return g < 0.002 ? 0.0 : g * g * GLOW_MOST; }
