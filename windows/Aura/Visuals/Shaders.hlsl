// Aura shaders: HLSL translation of mac/Sources/Aura/Visuals/Shaders.swift (MSL).
// Keep this file visually identical to the Mac version. Rules every effect follows:
//  - Time only ever advances smoothly (u.time is integrated on the CPU); audio never jolts time.
//  - Anything that loops around the screen edge uses periodic coordinates, so there are no seams.
//  - Colours come from the album palette; visualizers use the album art itself.
//  - Stars are soft Gaussians at least ~1px wide, so they never shimmer or alias.

struct Uniforms {
    float2 resolution;
    float time;
    float bass;
    float mid;
    float treble;
    float level;
    float beat;
    float4 color1;
    float4 color2;
    float4 color3;
    float thickness;
    float intensity;
    float cornerRadius;
    float notchWidth;
    float notchHeight;
    float speed;
    int style;
    int colorMode;
    float beatAge;
    float hasArt;
    float kick;
    float playing;
    float artMix;
    float prevHasArt;
    float2 pad0;
};

cbuffer UBuf : register(b0) { Uniforms u; };
cbuffer BandBuf : register(b1) { float4 bands4[16]; };
Texture2D art : register(t0);
Texture2D prevArt : register(t1);
SamplerState artSampler : register(s0);

#define BAND(i) (bands4[(i) >> 2][(i) & 3])

struct VOut {
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

VOut fullscreenVertex(uint vid : SV_VertexID) {
    float2 pos = float2(-1.0, -1.0);
    if (vid == 1) pos = float2(3.0, -1.0);
    if (vid == 2) pos = float2(-1.0, 3.0);
    VOut o;
    o.position = float4(pos, 0.0, 1.0);
    o.uv = pos * 0.5 + 0.5;
    o.uv.y = 1.0 - o.uv.y;
    return o;
}

// ================= helpers =================

float hash21(float2 p) {
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float2 hash22(float2 p) {
    float n = hash21(p);
    return float2(n, hash21(p + n + 17.3));
}

float vnoise(float2 p) {
    float2 i = floor(p);
    float2 f = frac(p);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    float2 w = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    return lerp(lerp(a, b, w.x), lerp(c, d, w.x), w.y);
}

float fbm(float2 p) {
    float v = 0.0;
    float a = 0.5;
    [unroll] for (int i = 0; i < 5; i++) {
        v += a * vnoise(p);
        p = float2(p.x * 1.6 - p.y * 1.2, p.x * 1.2 + p.y * 1.6) + float2(17.1, 9.2);
        a *= 0.5;
    }
    return v;
}

float sdRoundBox(float2 p, float2 b, float r) {
    float2 q = abs(p) - b + r;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

float2 rot2(float2 p, float a) {
    float c = cos(a), s = sin(a);
    return float2(c * p.x - s * p.y, s * p.x + c * p.y);
}

float3 camRay(float2 uv, float3 ro, float3 ta, float zoom) {
    float3 f = normalize(ta - ro);
    float3 r = normalize(cross(float3(0.0, 1.0, 0.0), f));
    float3 up = cross(f, r);
    return normalize(f * zoom + uv.x * r - uv.y * up);
}

float maxc(float3 c) { return max(c.r, max(c.g, c.b)); }

// Smoothly cycles through the three album colours.
float3 pal(float t) {
    t = frac(t);
    float3 a = u.color1.rgb;
    float3 b = u.color2.rgb;
    float3 c = u.color3.rgb;
    float s = t * 3.0;
    if (s < 1.0) return lerp(a, b, smoothstep(0.0, 1.0, s));
    if (s < 2.0) return lerp(b, c, smoothstep(0.0, 1.0, s - 1.0));
    return lerp(c, a, smoothstep(0.0, 1.0, s - 2.0));
}

float3 artOne(Texture2D tex, float has, float2 q, float lod) {
    if (has > 0.5) {
        return tex.SampleLevel(artSampler, q, lod).rgb;
    }
    float2 m = abs(frac(q * 0.5) * 2.0 - 1.0);
    return pal(m.x * 0.6 + m.y * 0.4 + vnoise(q * 3.0) * 0.3) * (0.45 + 0.55 * vnoise(q * 4.0 + 3.0));
}

// The album art at q. Between songs the old cover dissolves into the new one through a soft, blurred
// noise wipe (each spot turns over at its own moment), rather than a flat cross-fade.
float3 artAt(float2 q, float lod) {
    [branch] if (u.artMix >= 0.999) {
        return artOne(art, u.hasArt, q, lod);
    }
    float n = vnoise(q * 2.3 + 7.0) * 0.6 + vnoise(q * 5.1) * 0.4;
    float w = smoothstep(n - 0.35, n + 0.35, u.artMix * 1.7 - 0.35);
    float extra = 2.5 * sin(3.14159 * u.artMix);   // both covers soften mid-change
    float3 a = artOne(prevArt, u.prevHasArt, q, lod + extra);
    float3 b = artOne(art, u.hasArt, q, lod + extra * (1.0 - w));
    return lerp(a, b, w);
}

// Soft, anti-aliased twinkling stars. p and cell are in pixels; tw is a slow clock.
float3 starField(float2 p, float cell, float seed, float tw, float density) {
    float2 g = p / cell;
    float2 id = floor(g);
    float2 f = frac(g);
    float3 acc = float3(0.0, 0.0, 0.0);
    [unroll] for (int y = -1; y <= 1; y++) {
        [unroll] for (int x = -1; x <= 1; x++) {
            float2 c = id + float2(x, y);
            float h = hash21(c + seed);
            if (h > density) continue;
            float2 pos = float2(hash21(c + seed + 3.1), hash21(c + seed + 7.7));
            float2 dpx = (float2(x, y) + pos - f) * cell;
            float d2 = dot(dpx, dpx);
            float hs = frac(h * 13.0);
            float size = 0.9 + 1.7 * hs * hs * hs;
            float twk = 0.72 + 0.28 * sin(tw * (0.5 + frac(h * 31.0) * 0.7) + h * 50.0);
            float core = exp(-d2 / (size * size));
            float halo = exp(-sqrt(d2) / (size * 4.0)) * 0.1;
            float3 c3 = lerp(float3(1.0, 1.0, 1.0), pal(h * 3.0), 0.35);
            acc += c3 * (core + halo) * twk;
        }
    }
    return acc;
}

// ================= screen-edge glow =================

float4 rimFragment(VOut input) : SV_Target {
    float2 res = u.resolution;
    float2 p = input.uv * res - res * 0.5;

    float edge = -sdRoundBox(p, res * 0.5, u.cornerRadius);
    if (u.notchWidth > 1.0) {
        float extra = 40.0;
        float2 c = float2(0.0, -res.y * 0.5 + (u.notchHeight - extra) * 0.5);
        float sdN = sdRoundBox(p - c, float2(u.notchWidth * 0.5, (u.notchHeight + extra) * 0.5), u.cornerRadius * 0.6);
        edge = min(edge, sdN);
    }
    edge = max(edge, 0.0);

    float th = u.thickness * (1.0 + u.bass * 0.5 + u.beat * 0.2);
    if (edge > th * 7.0) {
        return float4(0.0, 0.0, 0.0, 0.0);
    }
    float reach = 1.0 - smoothstep(th * 4.0, th * 7.0, edge);

    float a = atan2(p.y / res.y, p.x / res.x) / 6.2831853 + 0.5;
    float2 ring = float2(cos(a * 6.2831853), sin(a * 6.2831853));
    float perim = 2.0 * (res.x + res.y);
    float t = u.time;
    float3 col = float3(0.0, 0.0, 0.0);
    float alpha = 0.0;

    if (u.style == 1) {
        // Neon tube.
        float inset = th * 0.18;
        float dl = abs(edge - inset);
        float tube = exp(-dl / (1.5 + th * 0.035));
        float bloom = exp(-edge / (th * 1.1)) * (0.35 + 0.65 * u.level);
        col = pal(a + t * 0.05);
        col = lerp(col, float3(1.0, 1.0, 1.0), tube * 0.5);
        alpha = clamp(tube + bloom * 0.6, 0.0, 1.0);
    } else if (u.style == 2) {
        // Spectrum bars, mirrored left/right.
        float m = abs(frac(a + 0.25) * 2.0 - 1.0);
        int bi = clamp(int(m * 63.0), 0, 63);
        float b = BAND(bi);
        float h = th * (0.15 + b * 1.25);
        float seg = frac(a * 160.0);
        float gap = smoothstep(0.0, 0.15, seg) * (1.0 - smoothstep(0.85, 1.0, seg));
        float bar = (1.0 - smoothstep(h * 0.8, h, edge)) * gap;
        float glow = exp(-edge / (th * 0.7)) * 0.3;
        col = pal(m * 0.9 + t * 0.02);
        col = lerp(col, float3(1.0, 1.0, 1.0), bar * b * 0.3);
        alpha = clamp(bar * (0.4 + 0.6 * b) + glow, 0.0, 1.0);
    } else if (u.style == 3) {
        // Aurora curtains.
        float wave = fbm(ring * 1.1 + float2(t * 0.12, t * 0.07));
        float w = th * (0.45 + 0.9 * wave + u.bass * 0.35);
        float rays = 0.55 + 0.45 * sin(a * 6.2831853 * 14.0 + t * 0.9 + wave * 8.0);
        alpha = exp(-edge / w) * (0.45 + 0.55 * rays);
        col = pal(wave * 1.3 + a + t * 0.02);
    } else if (u.style == 5) {
        // Ember: glowing coals and flames in album colours. Dark parts are transparent, never black.
        float n = fbm(ring * 6.4 + float2(0.0, edge / th * 1.3 - t * 0.9));
        float heat = n * exp(-edge / (th * 0.85)) * (1.15 + u.bass * 0.7);
        alpha = smoothstep(0.25, 0.9, heat);
        // The hottest parts lighten the album colour itself (no fixed fire tint, so sand stays sand).
        float3 hot = lerp(u.color1.rgb, lerp(u.color1.rgb, float3(1.0, 1.0, 1.0), 0.65), smoothstep(0.6, 1.2, heat));
        col = lerp(u.color2.rgb, hot, smoothstep(0.3, 0.85, heat));
    } else if (u.style == 6) {
        // Pulse: calm hot core; each beat sends a soft bloom out from the top centre.
        float glow = exp(-edge / (th * 0.75));
        float core = exp(-edge / (th * 0.14));
        col = lerp(u.color2.rgb, lerp(u.color1.rgb, float3(1.0, 1.0, 1.0), 0.15), core);
        float d = abs(frac(a - 0.25 + 0.5) - 0.5);
        float wd = (d - u.beatAge * 0.2) / 0.07;
        float wave = exp(-wd * wd) * exp(-u.beatAge * 1.0);
        alpha = glow * (0.28 + 0.22 * u.level) + core * 0.25 + wave * exp(-edge / (th * 0.7)) * 0.45;
        col = lerp(col, float3(1.0, 1.0, 1.0), wave * 0.2);
    } else if (u.style == 7) {
        // Starlight: still, softly twinkling stars gathered at the edges.
        float2 px = input.uv * res;
        float density = exp(-edge / (th * 0.9));
        float3 stars = starField(px, th * 0.45 + 10.0, 1.0, t * 0.35, 0.45)
                     + starField(px + 31.0, th * 0.8 + 14.0, 5.0, t * 0.28, 0.35) * 0.7;
        float haze = exp(-edge / (th * 0.7)) * (0.16 + 0.2 * u.bass);
        col = stars * density * (0.9 + 0.2 * u.beat) + pal(a + t * 0.015) * haze;
        alpha = clamp(maxc(col), 0.0, 1.0);
        col = col / max(alpha, 0.001);
    } else if (u.style == 8) {
        // Velvet: slow folds of fabric in album colours, catching light along the crests.
        float2 fq = ring * 0.9 + float2(edge / (th * 3.5) - t * 0.05, t * 0.02);
        float2 warp = float2(vnoise(fq * 1.3 + t * 0.03), vnoise(fq * 1.3 + float2(3.7, 1.1) - t * 0.025));
        float2 q = fq * 1.6 + warp * 0.9;
        float h = 0.6 * vnoise(q) + 0.3 * vnoise(q * 2.1 + 5.0) + 0.1 * vnoise(q * 4.3 + 9.0);
        float hx = 0.6 * vnoise(q + float2(0.05, 0.0)) + 0.3 * vnoise((q + float2(0.05, 0.0)) * 2.1 + 5.0) + 0.1 * vnoise((q + float2(0.05, 0.0)) * 4.3 + 9.0);
        float hy = 0.6 * vnoise(q + float2(0.0, 0.05)) + 0.3 * vnoise((q + float2(0.0, 0.05)) * 2.1 + 5.0) + 0.1 * vnoise((q + float2(0.0, 0.05)) * 4.3 + 9.0);
        float slope = length(float2(hx - h, hy - h)) * 9.0;
        float sheen = smoothstep(0.1, 0.8, slope);
        float3 deep = lerp(u.color2.rgb, u.color1.rgb, 0.3) * 0.45;
        float3 midc = u.color1.rgb * 0.85;
        float3 hi = lerp(u.color3.rgb, float3(1.0, 1.0, 1.0), 0.3);
        col = lerp(deep, midc, smoothstep(0.3, 0.7, h));
        col = lerp(col, hi, sheen * 0.65);
        alpha = exp(-edge / (th * 1.05)) * (0.6 + 0.4 * smoothstep(0.25, 0.75, h)) * (0.85 + 0.2 * u.level);
    } else if (u.style == 9) {
        // Lava: molten blobs in album colours drifting along the edges, merging and parting.
        float field = 0.0;
        float3 acc = float3(0.0, 0.0, 0.0);
        [unroll] for (int k = 0; k < 7; k++) {
            float fk = float(k);
            float ak = frac(fk / 7.0 + t * 0.008 * (1.0 + 0.4 * sin(fk * 1.7)) + 0.04 * sin(t * 0.05 + fk));
            float da = abs(frac(a - ak + 0.5) - 0.5) * perim;
            float ek = th * (0.4 + 0.35 * sin(t * 0.09 + fk * 2.1));
            float rk = th * (0.5 + 0.2 * sin(t * 0.07 + fk) + 0.25 * u.bass);
            float dd = da * da + (edge - ek) * (edge - ek);
            float fc = rk * rk / max(dd, 1.0);
            field += fc;
            acc += pal(fk / 7.0) * fc;
        }
        float base = exp(-edge / (th * 0.35)) * 1.2;
        field += base;
        acc += pal(a) * base;
        col = acc / max(field, 1e-3);
        float body = smoothstep(0.85, 1.15, field);
        float skin = smoothstep(0.85, 1.0, field) * (1.0 - smoothstep(1.0, 1.6, field));
        col = lerp(col, float3(1.0, 1.0, 1.0), skin * 0.2);
        alpha = clamp(body * 0.85 + smoothstep(0.2, 1.0, field) * 0.3, 0.0, 1.0);
    } else if (u.style == 10) {
        // Halo: a soft, breathing ring of light. Minimal and calm.
        float breathe = 0.85 + 0.1 * sin(t * 0.5) + 0.2 * u.level;
        float inner = exp(-edge / (th * 0.12));
        float outer = exp(-edge / (th * breathe));
        float drift = fbm(ring * 1.2 + float2(t * 0.04, 0.0));
        float3 c1 = pal(drift * 0.8);
        float3 c2 = pal(drift * 0.8 + 0.33);
        col = lerp(c2, lerp(c1, float3(1.0, 1.0, 1.0), 0.2), inner);
        alpha = outer * 0.5 + inner * 0.45;
    } else if (u.style == 11) {
        // Comets: bright heads with long tails gliding around the screen.
        float3 acc = float3(0.0, 0.0, 0.0);
        float am = 0.0;
        float inset = th * 0.25;
        [unroll] for (int k = 0; k < 4; k++) {
            float fk = float(k);
            float hd = frac(fk * 0.25 + t * 0.014 * (1.0 + fk * 0.13));
            bool fwd = (k % 2) == 0;
            float head = fwd ? hd : 1.0 - hd;
            float behind = fwd ? frac(head - a) : frac(a - head);
            float tailLen = 0.1 + 0.04 * u.level;
            float tail = exp(-behind / tailLen);
            float w = th * (0.06 + behind * 1.2);
            float rd = (edge - inset) / max(w, 1.0);
            float radial = exp(-rd * rd);
            float hdist = min(behind, 1.0 - behind) * perim;
            float hr = (edge - inset);
            float headGlow = exp(-(hdist * hdist + hr * hr * 2.0) / (th * th * 0.18));
            float3 c = pal(fk * 0.27);
            acc += c * tail * radial * 0.8 + lerp(c, float3(1.0, 1.0, 1.0), 0.55) * headGlow;
            am += tail * radial * 0.8 + headGlow;
        }
        float base = exp(-edge / (th * 0.5)) * 0.1;
        acc += pal(a) * base;
        am += base;
        col = acc / max(am, 1e-3);
        alpha = clamp(am, 0.0, 1.0);
    } else if (u.style == 12) {
        // Smoke: slow wisps in album colours curling off the edges.
        float2 sq = ring * 1.4 + float2(edge / (th * 2.5) - t * 0.12, t * 0.03);
        float2 w2 = float2(fbm(sq * 1.2 + t * 0.015), fbm(sq * 1.2 + float2(4.1, 2.3) - t * 0.015));
        float n = fbm(sq + w2 * 1.8);
        float wisp = smoothstep(0.38, 0.85, n);
        col = lerp(pal(n * 0.8 + a), float3(1.0, 1.0, 1.0), wisp * 0.12);
        alpha = wisp * exp(-edge / (th * 1.5)) * 0.75 + exp(-edge / (th * 0.3)) * 0.12;
    } else {
        // Plasma (default).
        float n = fbm(ring * 2.3 + float2(edge / (th * 1.5) - t * 0.6, t * 0.25));
        float w = th * (0.35 + 0.7 * n);
        float glow = exp(-edge / w);
        float core = exp(-edge / (w * 0.22));
        col = pal(a * 2.0 + n * 0.6 + t * 0.03);
        col = lerp(col, float3(1.0, 1.0, 1.0), core * 0.25 * (0.4 + u.beat));
        alpha = glow * (0.75 + 0.25 * n);
    }

    alpha = clamp(alpha * u.intensity * reach, 0.0, 1.0);
    alpha = min(alpha, maxc(col) * 1.15);   // never paint darkness over the desktop
    return float4(col * alpha, alpha);
}

// ================= 3D helpers =================

float2 sphereHit(float3 ro, float3 rd, float3 c, float r) {
    float3 oc = ro - c;
    float b = dot(oc, rd);
    float cc = dot(oc, oc) - r * r;
    float h = b * b - cc;
    if (h < 0.0) return float2(-1.0, -1.0);
    h = sqrt(h);
    return float2(-b - h, -b + h);
}

float3 glassBackdrop(float3 ro, float3 rd, float3 orb) {
    if (rd.z <= 0.0) return float3(0.01, 0.01, 0.01);
    float tp = (2.2 - ro.z) / rd.z;
    float3 p = ro + rd * tp;
    float2 q = p.xy / 1.55;
    float sd = sdRoundBox(q, float2(1.0, 1.0), 0.03);
    float3 bg = artAt(q * 0.3 + 0.5, 6.5) * 0.22;
    float3 panel = artAt(float2(q.x * 0.5 + 0.5, 0.5 - q.y * 0.5), 0.0);
    float3 col = lerp(bg, panel, 1.0 - smoothstep(-0.004, 0.004, sd));
    float2 sp = p.xy - orb.xy * 1.6;
    col *= 1.0 - 0.45 * exp(-dot(sp - float2(0.25, -0.3), sp - float2(0.25, -0.3)) * 1.6);
    col += pal(0.1) * exp(-dot(sp, sp) * 6.0) * 0.35;
    return col;
}

float3 glassEnv(float3 d) {
    float3 c = pal(0.6) * 0.06;
    c += exp(-abs(d.y - 0.55) * 22.0) * smoothstep(-0.2, 0.6, d.x) * 1.4;
    c += exp(-abs(d.x + 0.6) * 25.0) * smoothstep(-0.1, 0.5, d.y) * 0.8;
    c += pow(max(d.y, 0.0), 10.0) * 0.5;
    return c;
}

float rippleH(float2 p, float t, float beatAge) {
    float d = length(p);
    float x = d - beatAge * 0.42;
    float h = sin(x * 55.0) * exp(-x * x * 110.0) * exp(-beatAge * 1.2) * 0.6;
    [unroll] for (int k = 0; k < 5; k++) {
        float fk = float(k);
        float cyc = t * 0.16 + fk * 0.29;
        float age = frac(cyc) * 3.0;
        float2 c = (hash22(float2(floor(cyc), fk)) - 0.5) * float2(1.5, 0.85);
        float xk = length(p - c) - age * 0.28;
        h += sin(xk * 65.0) * exp(-xk * xk * 180.0) * exp(-age * 1.1) * 0.32;
    }
    return h;
}

// ================= visualizer =================

float4 vizFragment(VOut input) : SV_Target {
    float2 res = u.resolution;
    float2 uv = (input.uv * res - res * 0.5) / res.y;
    // Song change: the whole scene breathes in slightly while the covers dissolve.
    float swap = sin(3.14159 * u.artMix) * step(u.artMix, 0.999);
    uv *= 1.0 - 0.06 * swap;
    float2 px = input.uv * res;
    float t = u.time;
    float3 col = float3(0.0, 0.0, 0.0);

    if (u.style == 2) {
        // Tunnel
        float tz = t * 0.45;
        float2 bend = float2(sin(tz * 0.31) * 0.16 + sin(tz * 0.13) * 0.1, cos(tz * 0.23) * 0.11);
        float2 c = uv - bend;
        float r = max(length(c), 1e-3);
        float a = atan2(c.y, c.x);
        float z = 0.3 / r + tz;
        float2 ring = float2(cos(a), sin(a));
        float3 wall = artAt(float2(a / 3.14159265, z * 0.3), 0.0);
        float bump = fbm(ring * 1.3 + float2(z * 0.8, z * 0.35));
        float grooves = smoothstep(0.0, 0.1, abs(frac(z * 0.5) - 0.5));
        float light = (0.4 + 0.6 * bump) * (0.5 + 0.5 * grooves);
        float lr = frac(z * 0.25 - t * 0.15);
        float lightRing = exp(-abs(lr - 0.5) * 22.0);
        float fog = smoothstep(0.02, 0.55, r);
        col = wall * light * fog * (0.6 + 0.45 * u.level);
        col += pal(z * 0.03 + 0.2) * lightRing * fog * (0.2 + 0.4 * u.beat);
        col += lerp(pal(0.0), artAt(c * 2.0 + 0.5, 3.0), 0.5) * exp(-r * 9.0) * 0.9;
    } else if (u.style == 3) {
        // Liquid
        float tl = t * 0.2;
        float f = 0.0;
        float2 grad = float2(0.0, 0.0);
        [unroll] for (int i = 0; i < 6; i++) {
            float fi = float(i);
            float2 cpos = float2(sin(tl * (1.0 + fi * 0.13) + fi * 1.7), cos(tl * (0.8 + fi * 0.11) + fi * 2.3)) * float2(0.55, 0.3);
            float rad = 0.12 + BAND(i * 9) * 0.04 + u.bass * 0.025;
            float2 d = uv - cpos;
            float dd = max(dot(d, d), 1e-4);
            float k = rad * rad / dd;
            f += k;
            grad += -2.0 * k * d / dd;
        }
        float body = smoothstep(0.65, 1.35, f);
        float3 back = artAt(uv * 0.45 + 0.5, 5.0) * 0.3;
        float sx = clamp((f - 0.65) / 0.7, 0.0, 1.0);
        float lensSlope = 6.0 * sx * (1.0 - sx) / 0.7;
        float2 lg = grad * lensSlope;
        float2 refr = lg * 0.012 / (1.0 + length(lg) * 0.08);
        float3 inside = artAt(uv * 0.6 + 0.5 - refr, 0.5);
        col = lerp(back, inside * 0.85, body * 0.7);
        float3 n = normalize(float3(-lg * 0.03, 1.0));
        col += pow(max(dot(n, normalize(float3(-0.4, -0.5, 0.75))), 0.0), 40.0) * body * 0.3;
        float skin = smoothstep(0.55, 1.0, f) * (1.0 - smoothstep(1.0, 1.7, f));
        col += pal(f * 0.1) * skin * 0.15;
        col *= 0.88;
    } else if (u.style == 4) {
        // Warp
        float3 acc = float3(0.0, 0.0, 0.0);
        [unroll] for (int L = 0; L < 5; L++) {
            float fl = float(L);
            float depth = frac(fl * 0.2 + t * 0.022);
            float scale = lerp(16.0, 0.9, depth);
            float2 g = uv * scale + float2(fl * 13.7, fl * 7.1);
            float2 id = floor(g);
            float2 f = frac(g) - 0.5;
            float h = hash21(id);
            float2 off = (hash22(id + 2.3) - 0.5) * 0.55;
            float dpx = length(f - off) / scale * res.y;
            float size = lerp(0.7, 2.6, depth);
            float star = exp(-dpx * dpx / (size * size)) + exp(-dpx / (size * 5.0)) * 0.08;
            float fade = smoothstep(0.0, 0.3, depth) * (1.0 - smoothstep(0.82, 1.0, depth));
            float3 sc = lerp(float3(1.0, 1.0, 1.0), artAt((id + off) / scale * 0.35 + 0.5, 2.0), 0.65);
            acc += sc * star * fade * step(h, 0.7);
        }
        col = acc * (1.1 + u.beat * 0.4);
        col += artAt(uv * 0.6 + 0.5, 4.0) * (0.12 + exp(-length(uv) * 2.2) * (0.55 + 0.25 * u.level));
    } else if (u.style == 5) {
        // Hyperspace
        float r = length(uv);
        float ang = atan2(uv.y, uv.x) / 6.2831853 + 0.5;
        [unroll] for (int L = 0; L < 4; L++) {
            float fl = float(L);
            float cells = 90.0 + fl * 60.0;
            float cid = floor(ang * cells);
            float h = hash21(float2(cid, fl * 7.3));
            float z = frac(frac(h * 43.7) - t * (0.03 + 0.01 * fl));
            float rp = 0.035 / max(z, 0.02);
            float len = rp * (0.05 + 0.3 * u.bass + 0.12 * u.beat);
            float cAng = (cid + 0.5 + (h - 0.5) * 0.6) / cells;
            float dAng = abs(ang - cAng) * 6.2831853 * r;
            float w = 0.0014 + 0.004 * (1.0 - z);
            float radial = smoothstep(rp - len, rp, r) * (1.0 - smoothstep(rp, rp + 0.006, r));
            float st = radial * (1.0 - smoothstep(0.0, w, dAng)) * smoothstep(0.0, 0.15, z) * (1.0 - smoothstep(0.8, 1.0, z));
            float3 sc = artAt(float2(cos(cAng * 6.2831853), sin(cAng * 6.2831853)) * 0.38 + 0.5, 1.0);
            col += (sc * 1.4 + 0.3) * st;
        }
        float pr = 0.12 + u.kick * 0.008;
        float inside = 1.0 - smoothstep(pr - 0.004, pr, r);
        col = lerp(col, artAt(uv / (pr * 2.0) + 0.5, 0.0), inside);
        col += pal(t * 0.02) * exp(-abs(r - pr) * 60.0) * (0.45 + u.beat * 0.5);
        col += pal(0.3) * exp(-r * 5.0) * 0.12;
    } else if (u.style == 6) {
        // Kaleidoscope
        float r = length(uv);
        float a = atan2(uv.y, uv.x) + t * 0.06;
        float seg = 6.2831853 / 8.0;
        a = fmod(a, seg);
        if (a < 0.0) a += seg;
        a = abs(a - seg * 0.5);
        float zoom = 1.5 + 0.3 * sin(t * 0.12) - u.bass * 0.2;
        float2 q = float2(cos(a), sin(a)) * r * zoom;
        float2 drift = float2(sin(t * 0.04), cos(t * 0.03)) * 0.35;
        float3 c1 = artAt(q + 0.5 + drift, 0.0);
        float3 c2 = artAt(rot2(q, 1.3) * 0.6 + 0.5 - drift, 0.0);
        col = lerp(c1, c2, 0.35 + 0.15 * sin(t * 0.25)) * (0.85 + u.beat * 0.35);
        col *= 0.8 + 0.2 * smoothstep(0.0, 0.06, abs(a - seg * 0.5));
    } else if (u.style == 7) {
        // Infinite Zoom
        float zp = t * 0.06;
        float tz = frac(zp);
        float2 p = rot2(uv, t * 0.015) / exp2(tz);
        float m = max(abs(p.x), abs(p.y));
        float k = floor(-log2(max(m, 1e-4) / 0.42));
        float2 q = rot2(p * exp2(k), (k + floor(zp)) * 0.1);
        float mq = max(abs(q.x), abs(q.y));
        col = artAt(q / 0.84 + 0.5, 0.0);
        float shade = lerp(0.55, 1.0, 1.0 - smoothstep(0.36, 0.42, mq));
        float seam = exp(-abs(mq - 0.42) * 320.0);
        col = col * shade + pal(k * 0.15) * seam * (0.3 + 0.35 * u.beat) + seam * 0.08;
        col *= 0.85 + 0.25 * u.level;
    } else if (u.style == 8) {
        // Galaxy
        float r = length(uv) + 1e-4;
        float2 sw = rot2(uv, log(r) * 2.6 - t * 0.06);
        float2 wq = sw * 3.0;
        float2 warp = float2(fbm(wq + t * 0.025), fbm(wq + float2(2.7, 5.1) - t * 0.02));
        float dust = fbm(wq * 0.9 + warp * 1.6);
        float a = atan2(sw.y, sw.x);
        float arms = pow(0.5 + 0.5 * cos(a * 2.0), 2.0);
        float3 artc = artAt(sw * 0.45 + 0.5 + (warp - 0.5) * 0.2, 1.5);
        float3 dustc = lerp(pal(r * 0.7 + dust * 0.3), artc, 0.6);
        col = dustc * arms * dust * dust * exp(-r * 1.6) * 2.6;
        col += dustc * pow(dust, 3.0) * exp(-r * 1.1) * 0.7;
        col += lerp(float3(1.0, 0.95, 0.88), artAt(uv * 1.5 + 0.5, 2.0), 0.4) * exp(-r * 9.0) * (0.9 + 0.3 * u.beat);
        col += starField(rot2(uv, t * 0.008) * res.y + res * 0.5, 18.0, 2.0, t * 0.3, 0.3) * 0.5;
        col += starField(rot2(uv, t * 0.004) * res.y * 0.6 + res * 0.5, 30.0, 9.0, t * 0.25, 0.25) * 0.35;
        col += col * col * 0.25;
    } else if (u.style == 9) {
        // Cover
        float2 bq = uv * 0.42 / (1.0 + 0.06 * sin(t * 0.05)) + 0.5 + float2(sin(t * 0.04), cos(t * 0.03)) * 0.06;
        col = artAt(bq, 6.0) * 0.55;
        col += starField(px + float2(0.0, t * 10.0), 26.0, 9.0, t * 0.3, 0.3) * 0.5;
        float2 fq = rot2(uv, sin(t * 0.15) * 0.03) / (0.66 * (1.0 + u.kick * 0.025));
        float sd = sdRoundBox(fq, float2(0.5, 0.5), 0.06);
        float2 kq = fq * (0.9 - 0.05 * sin(t * 0.07)) + 0.5 + float2(sin(t * 0.05), cos(t * 0.04)) * 0.03;
        float3 fg = artAt(kq, 0.0);
        float inside = 1.0 - smoothstep(-0.004, 0.004, sd);
        col += pal(t * 0.03) * exp(-max(sd, 0.0) * 9.0) * (1.0 - inside) * (0.3 + 0.5 * u.bass);
        col = lerp(col, fg, inside);
    } else if (u.style == 13) {
        // Glass Orb
        float3 ro = float3(sin(t * 0.05) * 0.7, sin(t * 0.04) * 0.35, -3.4);
        float3 rd = camRay(uv, ro, float3(0.0, 0.0, 0.6), 1.6);
        float3 oc = float3(sin(t * 0.09) * 0.25, sin(t * 0.13) * 0.12, 0.0);
        float orR = 0.6 * (1.0 + u.kick * 0.012);
        float3 sc = oc + float3(cos(t * 0.15) * 1.3, sin(t * 0.2) * 0.35, sin(t * 0.15) * 0.7);
        float scR = 0.2;
        col = glassBackdrop(ro, rd, oc);
        float2 h1 = sphereHit(ro, rd, oc, orR);
        float2 h2 = sphereHit(ro, rd, sc, scR);
        bool use2 = h2.x > 0.0 && (h1.x < 0.0 || h2.x < h1.x);
        float3 cc = use2 ? sc : oc;
        float cr = use2 ? scR : orR;
        float hx = use2 ? h2.x : h1.x;
        if (hx > 0.0) {
            float3 P = ro + rd * hx;
            float3 N = normalize(P - cc);
            float F = 0.04 + 0.96 * pow(1.0 - max(dot(-rd, N), 0.0), 5.0);
            float3 refl = glassEnv(reflect(rd, N));
            float3 refrCol = float3(0.0, 0.0, 0.0);
            [unroll] for (int ch = 0; ch < 3; ch++) {
                float ior = 1.45 + 0.025 * float(ch);
                float3 r1 = refract(rd, N, 1.0 / ior);
                float t1 = sphereHit(P + r1 * 1e-3, r1, cc, cr).y;
                float3 P2 = P + r1 * max(t1, 0.0);
                float3 N2 = normalize(P2 - cc);
                float3 r2 = refract(r1, -N2, ior);
                if (dot(r2, r2) < 0.5) r2 = reflect(r1, -N2);
                refrCol[ch] = glassBackdrop(P2, r2, oc)[ch];
            }
            col = lerp(refrCol * float3(0.96, 0.98, 1.0), refl, F);
            col += pow(max(dot(reflect(rd, N), normalize(float3(0.5, 0.6, -0.5))), 0.0), 220.0) * 1.6;
            col += pal(0.0) * pow(1.0 - max(dot(-rd, N), 0.0), 3.0) * 0.25;
        }
    } else if (u.style == 14) {
        // Drift
        col = artAt(uv * 0.4 + 0.5, 7.0) * 0.18 + starField(px, 28.0, 12.0, t * 0.3, 0.3) * 0.4;
        float s = t * 0.03;
        float base = frac(s * 12.0);
        float idBase = floor(s * 12.0);
        float2 sway = float2(sin(t * 0.06), cos(t * 0.045)) * 0.4;
        [loop] for (int j = 0; j < 12; j++) {
            float depth = (float(j) + base) / 12.0;
            float id = float(j) - idBase;
            float2 hp = hash22(float2(id, 3.7));
            float z = lerp(7.0, 0.7, depth);
            float2 sp = ((hp - 0.5) * float2(7.0, 4.0) + sway) / z;
            float size = 1.0 / z;
            float ang = (hash21(float2(id, 9.1)) - 0.5) * 0.7 + sin(t * 0.12 + id) * 0.06;
            float2 q = rot2(uv - sp, -ang) / size;
            float blurAmt = abs(depth - 0.62);
            float soft = 0.004 / size + blurAmt * 0.08;
            float fade = smoothstep(0.0, 0.25, depth) * (1.0 - smoothstep(0.88, 1.0, depth));
            float shadow = (1.0 - smoothstep(-0.05, 0.15, sdRoundBox(q - float2(0.04, 0.06), float2(0.5, 0.5), 0.05))) * 0.45;
            col *= 1.0 - shadow * fade;
            float mask = 1.0 - smoothstep(-soft, soft, sdRoundBox(q, float2(0.5, 0.5), 0.035));
            if (mask * fade > 0.001) {
                float3 c = artAt(q + 0.5, blurAmt * 9.0) * (0.7 + 0.3 * depth);
                float swp = q.x + q.y - sin(t * 0.25 + id) * 0.8;
                c += exp(-swp * swp * 18.0) * 0.08;
                col = lerp(col, c, mask * fade);
            }
        }
    } else if (u.style == 15) {
        // Shards
        float N = 9.0;
        float hb = 0.4;
        float cell = 2.0 * hb / N;
        float2 g = (uv + hb) / cell;
        float e = 0.05 + 0.06 * (0.5 + 0.5 * sin(t * 0.2)) + 0.1 * u.bass + 0.08 * u.kick;
        float2 gc = float2(N * 0.5, N * 0.5);
        col = artAt(uv * 0.35 + 0.5, 7.0) * 0.2 + starField(px, 30.0, 4.0, t * 0.3, 0.25) * 0.35;
        col += pal(0.2) * exp(-length(uv) * 2.5) * (0.15 + 0.3 * u.bass);
        float bestZ = -1e9;
        float3 best = float3(0.0, 0.0, 0.0);
        float bestMask = 0.0;
        float2 gi = floor(g);
        [loop] for (int y = -1; y <= 1; y++) {
            [loop] for (int x = -1; x <= 1; x++) {
                float2 cid = gi + float2(x, y);
                if (cid.x < 0.0 || cid.y < 0.0 || cid.x >= N || cid.y >= N) continue;
                float2 s = cid + 0.5 + (hash22(cid) - 0.5) * 0.8;
                float2 dir = normalize(s - gc + 1e-3);
                float h = hash21(cid + 4.2);
                float zi = h * 2.0 - 1.0 + length(s - gc) / N;
                float2 off = dir * e * (0.6 + 0.8 * h) * length(s - gc) * 0.32;
                float rot = (hash21(cid + 8.8) - 0.5) * e * 2.0;
                float scl = 1.0 + zi * e * 0.4;
                float2 local = rot2(g - (s + off), -rot) / scl + s;
                float2 li = floor(local);
                float dmin = 1e9, d2 = 1e9;
                float2 nid = float2(-99.0, -99.0);
                [unroll] for (int yy = -1; yy <= 1; yy++) {
                    [unroll] for (int xx = -1; xx <= 1; xx++) {
                        float2 c2 = li + float2(xx, yy);
                        float2 s2 = c2 + 0.5 + (hash22(c2) - 0.5) * 0.8;
                        float dd = length(local - s2);
                        if (dd < dmin) { d2 = dmin; dmin = dd; nid = c2; }
                        else if (dd < d2) { d2 = dd; }
                    }
                }
                bool inside = all(nid == cid) && local.x >= 0.0 && local.y >= 0.0 && local.x <= N && local.y <= N;
                if (inside && zi > bestZ) {
                    bestZ = zi;
                    float3 c = artAt(local / N, 0.0);
                    c *= 1.0 + (h - 0.5) * e * 3.0;
                    float border = smoothstep(0.0, 0.07, d2 - dmin);
                    c += (1.0 - border) * lerp(float3(1.0, 1.0, 1.0), pal(h), 0.5) * 0.35;
                    best = c;
                    bestMask = 1.0;
                }
            }
        }
        col = lerp(col, best, bestMask);
    } else if (u.style == 16) {
        // Ripples
        float e = 0.0015;
        float h0 = rippleH(uv, t, u.beatAge);
        float hx = rippleH(uv + float2(e, 0.0), t, u.beatAge);
        float hy = rippleH(uv + float2(0.0, e), t, u.beatAge);
        float2 grad = float2(hx - h0, hy - h0) / e;
        float3 n = normalize(float3(-grad * 0.02, 1.0));
        float2 ruv = uv + grad * 0.0008;
        float2 q = ruv / 0.9;
        float sd = sdRoundBox(q, float2(0.5, 0.5), 0.02);
        float3 water = pal(0.55) * 0.04 + artAt(ruv * 0.5 + 0.5, 6.0) * 0.15;
        float3 below = lerp(water, artAt(q + 0.5, 0.0), 1.0 - smoothstep(-0.003, 0.003, sd));
        float caustic = clamp(length(grad) * 0.015, 0.0, 1.0);
        float spec = pow(max(dot(reflect(float3(0.0, 0.0, -1.0), n), normalize(float3(-0.3, -0.5, 0.8))), 0.0), 120.0);
        col = below * (0.85 + caustic * 0.5) + spec * lerp(float3(1.0, 1.0, 1.0), pal(0.0), 0.3) * 1.1;
        col += pal(0.3) * (1.0 - n.z) * 0.6;
        [unroll] for (int k = 0; k < 6; k++) {
            float fk = float(k);
            float2 bp = float2(sin(t * 0.05 * (1.0 + fk * 0.2) + fk * 2.0) * 0.8, cos(t * 0.04 * (1.0 + fk * 0.15) + fk) * 0.4);
            float2 db = uv - bp;
            col += pal(fk * 0.2) * exp(-dot(db, db) / 0.002) * 0.25;
        }
    } else {
        // Nebula (default)
        float2 q = uv * 1.8;
        float2 w = float2(fbm(q + t * 0.04), fbm(q + float2(5.2, 1.3) - t * 0.03));
        float n = fbm(q + 2.2 * w + u.bass * 0.3);
        float3 artc = artAt(uv * 0.55 + 0.5 + (w - 0.5) * 0.35, 1.0);
        float3 gas = lerp(pal(n), artc, 0.55);
        col = gas * (0.1 + 1.4 * n * n);
        col += artc * pow(n, 4.0) * (0.6 + u.beat * 0.6);
        col += starField(px, 26.0, 1.0, t * 0.3, 0.35) * 0.55;
    }

    col *= u.intensity;
    col = 1.0 - exp(-col * 1.4);
    col *= 1.0 - 0.35 * dot(input.uv - 0.5, input.uv - 0.5) * 2.0;
    return float4(col, 1.0);
}
