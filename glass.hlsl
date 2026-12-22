// The Glass bubble: a sheet of glass with a rounded, convex rim, lit from the
// top left. The middle is flat, so what is behind it stays where it is; only
// the rim bends light (Snell's law), always inward, more the closer to the edge.
sampler2D Back : register(s0);
float2 Size    : register(c0);   // of the glass, in DIPs
float4 Shape   : register(c1);   // corner radius, rim width, glass thickness, extra height above the top edge (notch)
float4 Side    : register(c2);   // inset of the glass left and right (the notch's ears), how much the corners ease in (0 to 0.6)
float4 Optics  : register(c3);   // refractive index, its spread over red..blue, highlight strength, saturation
float4 Tint    : register(c4);   // colour
float TintAmount : register(c5);
static const float2 Prism = float2(1.1, 0.25);  // DIPs red and blue are apart from green all over the glass
static const float RimSoft = 14;  // DIPs, at the very edge

// Distance to the edge (negative inside) of a rounded rectangle.
float Edge(float2 p, float2 half_, float r) {
    float2 q = abs(p) - half_ + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

// How far a ray straight from the viewer lands sideways after a rim this steep.
float Bend(float slope, float depth, float n) {
    float s1 = slope / sqrt(1 + slope * slope);
    float a = asin(min(s1, 0.9995)) - asin(min(s1, 0.9995) / n);
    return depth * tan(a);
}

float4 main(float2 uv : TEXCOORD) : COLOR {
    float2 p = uv * Size;
    float up = Shape.w;
    float2 half_ = float2(Size.x - 2 * Side.x, Size.y + up) / 2;
    float2 c = p - float2(Size.x / 2, (Size.y - up) / 2);
    float r = min(Shape.x, min(half_.x, half_.y));
    float d = Edge(c, half_, r);
    // The corners ease in and out of the straight sides (Bubble.Corner), which takes a sliver
    // off the circle where it would start. Fitted to that curve, to 0.02 of a pixel.
    float ease = Side.y;
    float2 in_ = half_ - abs(c);
    float along = abs(in_.x - in_.y) / r - (1.02 - 0.27 * ease);
    along /= along < 0 ? 0.2 + 0.33 * ease : 0.25 + 0.38 * ease;
    float hump = saturate(1 - along * along);
    if (in_.x < r * 1.6 && in_.y < r * 1.6) d += r * 0.0347 * ease * ease * hump * hump * hump;
    // Which way is out. It turns as gradually as the outline does, over the whole curve, so
    // light bends smoothly around the corner and not along a crease.
    float reach = min(max((1 + ease) * r, Shape.y), min(half_.x, half_.y));
    float2 q = abs(c) - half_ + reach;
    float2 dir = q.x > 0 && q.y > 0 ? normalize(pow(max(q, 0) / reach, 1 + 2.4 * ease) + 0.00001) : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    dir *= float2(c.x < 0 ? -1 : 1, c.y < 0 ? -1 : 1);

    // The rim's cross-section is a squircle: h = (1 - (1 - t)^4)^(1/4).
    float t = saturate(-d / Shape.y);
    float k = 1 - t, k4 = k * k * k * k;
    float h4 = max(1 - k4, 0.0004);
    float height = sqrt(sqrt(h4));
    float slope = k * k * k / (h4 / height) * (Shape.z / Shape.y);
    float depth = Shape.z * (0.35 + 0.65 * height);
    float3 n = Optics.x + Optics.y * float3(-1, 0, 1);
    float3 far_ = t < 1 ? float3(Bend(slope, depth, n.r), Bend(slope, depth, n.g), Bend(slope, depth, n.b)) : 0;
    // Close to the edge the rim squeezes a wide strip of what is behind it into a few
    // pixels. Reading single points of that strip draws hard lines all around: each pixel
    // averages its part of it instead.
    float2 to = dir / Size, prism = Prism / Size;
    float wide = RimSoft * smoothstep(0, 1, k);
    float3 col = 0;
    for (int i = -4; i <= 4; i++) {
        float3 at = max(far_ + wide * i / 4.0, -max(-d, 0));
        col += float3(tex2Dlod(Back, float4(uv - to * at.r - prism, 0, 0)).r, tex2Dlod(Back, float4(uv - to * at.g, 0, 0)).g, tex2Dlod(Back, float4(uv - to * at.b + prism, 0, 0)).b)
             * (5 - abs(i)) / 25.0;
    }

    float l = dot(col, float3(0.2126, 0.7152, 0.0722));
    col = saturate(lerp(l, col, Optics.w));
    float3 raw = col;
    col = lerp(col, Tint.rgb, TintAmount);

    // The light: a thin bright line where the rim faces it, a weaker one opposite,
    // where it leaves the glass again, and a soft glow just inside. It carries some of
    // the colour behind it.
    float face = dot(dir, float2(-0.6, -0.8));
    float lit = face > 0 ? face * face : 0.55 * face * face;
    float gone = -d;
    float rim = exp(-gone * gone / 1.1), glow = exp(-gone / (Shape.y * 0.3));
    float3 light = lerp(1, raw, 0.35);
    col += light * Optics.z * (rim * (0.16 + 0.84 * lit) + glow * 0.16 * lit);
    return float4(saturate(col), 1);
}

// One direction of a Gaussian blur: a sample every third of its standard deviation, so
// nothing falls between them. `Step` is that distance, in texture coordinates.
float2 Step : register(c0);
float4 soft(float2 uv : TEXCOORD) : COLOR {
    float3 sum = 0;
    float all = 0;
    for (int i = -8; i <= 8; i++) {
        float w = exp(-i * i / 18.0);
        sum += tex2Dlod(Back, float4(uv + Step * i, 0, 0)).rgb * w;
        all += w;
    }
    return float4(sum / all, 1);
}
