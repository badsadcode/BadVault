// The Sketchpad's paper on a dark theme: light and dark change places, colours keep their hue. Only for the screen.
// Compiled to DarkPaper.ps (ps_2_0), which is what the app uses:  python tools/build_shader.py
// Controls/DarkPaper.cs has the same sums, for the colour buttons.
sampler2D sheet : register(s0);
float4 paper : register(c0); // what white becomes

float4 main(float2 at : TEXCOORD) : COLOR
{
    float4 c = tex2D(sheet, at);
    float3 i = 1 - c.rgb;
    float3 turned = saturate(float3(
        dot(i, float3(-0.574, 1.430, 0.144)),
        dot(i, float3(0.426, 0.430, 0.144)),
        dot(i, float3(0.426, 1.430, -0.856))));
    return float4(lerp(paper.rgb, 1, turned) * c.a, c.a);
}
