// The quick search as two sheets of glass: the bar, black at the top and clear at the
// bottom, and the list below it. Both have a convex rim that bends what is behind it.
cbuffer Look : register(b0) {
    float4 BoxA, BoxB;   // left, top, right, bottom (pixels)
    float4 GeoA, GeoB;   // corner radius (points), how visible, black at the top 0..1, tint
    float4 Pic;          // picture width and height (pixels), pixels per point, corner easing
    float4 Optics;       // refractive index, its spread over red..blue, light, saturation
    float4 Rim;          // rim width, thickness (x width), softness at the edge, colour fringe (points)
    float4 More;         // extra tint over something bright, frost of the bar, frost of the list, shadow
    float4 Step;
};
Texture2D Sharp : register(t0);
Texture2D Wide  : register(t1);
SamplerState Smp : register(s0);
static const float3 TINT = float3(0.045, 0.047, 0.06), L = float3(0.2126, 0.7152, 0.0722);

struct V { float4 pos : SV_Position; float2 uv : TEXCOORD; };
V vs(uint i : SV_VertexID) {
    V v; v.uv = float2((i << 1) & 2, i & 2);
    v.pos = float4(v.uv * float2(2, -2) + float2(-1, 1), 0, 1); return v;
}
float4 soft(V v) : SV_Target {
    float3 sum = 0; float all = 0;
    for (int i = -8; i <= 8; i++) { float w = exp(-i * i / 18.0); sum += Sharp.SampleLevel(Smp, v.uv + Step.xy * i, 0).rgb * w; all += w; }
    return float4(sum / all, 1);
}
float Edge(float2 p, float2 h, float r) { float2 q = abs(p) - h + r; return length(max(q, 0)) + min(max(q.x, q.y), 0) - r; }
float Bend(float slope, float depth, float n) { float s = min(slope / sqrt(1 + slope * slope), 0.9995); return depth * tan(asin(s) - asin(s / n)); }
float Noise(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

// Distance to the edge of one sheet (points, negative inside).
float Sheet(float2 pos, float4 box, float radius, out float2 c, out float2 h, out float r) {
    float S = Pic.z;
    h = (box.zw - box.xy) / S / 2;
    c = (pos - (box.xy + box.zw) / 2) / S;
    r = min(radius, min(h.x, h.y));
    float d = Edge(c, h, r), ease = Pic.w * saturate((min(h.x, h.y) / max(r, 0.01) - 1) / 0.6);
    float2 in_ = h - abs(c);
    float along = abs(in_.x - in_.y) / r - (1.02 - 0.27 * ease);
    along /= along < 0 ? 0.2 + 0.33 * ease : 0.25 + 0.38 * ease;
    float hump = saturate(1 - along * along);
    if (in_.x < r * 1.6 && in_.y < r * 1.6) d += r * 0.0347 * ease * ease * hump * hump * hump;
    return d;
}

// The notch: its upper corners are above the screen, and at the top its sides are quarter circles that curve out into the edge.
float Ears(float2 pos, float ear, inout float d, out float2 dir) {
    float S = Pic.z, y = (pos.y - BoxA.y) / S, x = (pos.x - (BoxA.x + BoxA.z) / 2) / S, beside = abs(x) - (BoxA.z - BoxA.x) / S / 2;
    dir = 0;
    if (ear <= 0 || y >= ear) return 0;
    float2 away = float2(ear - beside, ear - y); float far = max(length(away), 0.001);
    d = beside > ear ? beside - ear + 0.5 : ear - far;
    dir = away / far * float2(x < 0 ? -1 : 1, 1);
    return 1;
}

float4 glass(V v) : SV_Target {
    float S = Pic.z, ear = Step.x;
    float4 boxA = BoxA; if (ear > 0) boxA.y -= 40 * S;
    float2 cA, hA, cB, hB; float rA, rB;
    float dA = GeoA.y > 0 ? Sheet(v.pos.xy, boxA, GeoA.x, cA, hA, rA) : 1000;
    float2 earDir; float onEar = Ears(v.pos.xy, ear, dA, earDir);
    float dB = GeoB.y > 0 ? Sheet(v.pos.xy, BoxB, GeoB.x, cB, hB, rB) : 1000;
    // Shadows first: soft, a little lower than the glass, only outside of it.
    float2 cs, hs; float rs;
    float sA = GeoA.y > 0 ? Sheet(v.pos.xy - float2(0, 7 * S), boxA, GeoA.x, cs, hs, rs) : 1000;
    float sB = GeoB.y > 0 ? Sheet(v.pos.xy - float2(0, 9 * S), BoxB, GeoB.x, cs, hs, rs) : 1000;
    float shadow = 1 - (1 - More.w * GeoA.y / (1 + exp(sA / 6.5))) * (1 - More.w * GeoB.y / (1 + exp(sB / 7.5)));
    bool bar = dA < 0.6 || dA <= dB;   // the list comes out from behind the bar
    float d = bar ? dA : dB, vis = bar ? GeoA.y : GeoB.y;
    float cover = saturate(0.5 - d * S);
    if (cover <= 0) return float4(0, 0, 0, shadow);

    float2 c = bar ? cA : cB, h = bar ? hA : hB; float r = bar ? rA : rB;
    float black = bar ? GeoA.z : GeoB.z, tint = bar ? GeoA.w : GeoB.w, frost = bar ? More.y : More.z;
    float tall = ear > 0 && bar ? (BoxA.w - BoxA.y) / S / 2 : h.y, down = ear > 0 && bar ? (v.pos.y - BoxA.y) / S : c.y + h.y;
    float rimW = min(tall * 0.62, Rim.x), ease = Pic.w;
    float reach = min(max((1 + ease) * r, rimW), min(h.x, h.y));
    float2 q = abs(c) - h + reach;
    float2 dir = q.x > 0 && q.y > 0 ? normalize(pow(abs(max(q, 0) / reach), 1 + 2.4 * ease * saturate((min(h.x, h.y) / r - 1) / 0.6)) + 0.00001) : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    dir *= float2(c.x < 0 ? -1 : 1, c.y < 0 ? -1 : 1);
    if (onEar > 0 && bar) dir = earDir;

    float t = saturate(-d / rimW), k = 1 - t, k4 = k * k * k * k;
    float h4 = max(1 - k4, 0.0004), height = sqrt(sqrt(h4));
    float slope = k * k * k / (h4 / height) * Rim.y, depth = rimW * Rim.y * (0.35 + 0.65 * height);
    float3 n = Optics.x + Optics.y * float3(-1, 0, 1);
    float3 far_ = t < 1 ? float3(Bend(slope, depth, n.r), Bend(slope, depth, n.g), Bend(slope, depth, n.b)) : 0;
    float2 uv = v.pos.xy / Pic.xy, to = dir * S / Pic.xy, fringe = Rim.w * float2(1, 0.23) * S / Pic.xy;
    float wide = Rim.z * smoothstep(0, 1, k);
    float3 col = 0, haze = 0;
    for (int i = -4; i <= 4; i++) {
        float3 at = max(far_ + wide * i / 4.0, -max(-d, 0));
        float w = (5 - abs(i)) / 25.0;
        float2 a = uv - to * at.r - fringe, b = uv - to * at.g, e = uv - to * at.b + fringe;
        col += w * float3(Sharp.SampleLevel(Smp, a, 0).r, Sharp.SampleLevel(Smp, b, 0).g, Sharp.SampleLevel(Smp, e, 0).b);
        haze += w * float3(Wide.SampleLevel(Smp, a, 0).r, Wide.SampleLevel(Smp, b, 0).g, Wide.SampleLevel(Smp, e, 0).b);
    }
    col = lerp(col, haze, frost);
    col = saturate(lerp(dot(col, L), col, Optics.w));
    float3 raw = col;
    float bright = dot(Wide.SampleLevel(Smp, uv, 0).rgb, L);
    col = lerp(col, TINT, saturate(tint + More.x * bright));

    float y = saturate(down / (2 * tall) * 1.12 - 0.12);
    float fade = y * y * (3 - 2 * y), seen = lerp(1, 0.02 + 0.90 * fade, black);
    col *= seen;
    float under = saturate(dot(dir, float2(0.25, 0.97))), above = saturate(dot(dir, float2(-0.6, -0.8)));
    float lit = max(under * under, lerp(0.8, 0.45, black) * above * above), gone = -d, show_ = lerp(1, 0.14 + 0.86 * fade, black);
    col += lerp(1, raw, 0.4) * Optics.z * show_ * (exp(-gone * gone / 0.9) * (0.16 + 0.60 * lit) + exp(-gone / (rimW * 0.3)) * 0.11 * lit);
    col += (Noise(v.pos.xy) - 0.5) / 255;
    float a_ = cover * vis;
    return float4(saturate(col) * a_, a_ + shadow * (1 - a_));
}
