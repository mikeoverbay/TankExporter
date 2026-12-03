#version 330 compatibility
//bakedPass_fragment.glsl
//Multiplies the colour buffer (blend DST_COLOR, ZERO) by the baked shadow at each pixel's world position.
layout (location = 0) out vec4 gColor;

uniform sampler2D depthMap;   // copy of the depth buffer (terrain only at this point)
uniform sampler2D normalMap;  // gNormal: the terrain's world normal
uniform float darkness;       // brightness left in full shadow
flat in mat4 invViewProj;

// Baked environment shadow (modBakedShadow.vb): terrain + trees seen from the shadow light, 3x3 PCF.
// Returns 1 = lit, 0 = in shadow. The position is pushed out along the normal by 3 texels so
// surfaces don't shadow themselves.
uniform sampler2DShadow bakedShadow;
uniform mat4 bakedMatrix;
uniform int use_baked;
uniform float bakedTexel; // metres per shadow map texel
float baked_shadow(vec3 wp, vec3 wn){
    if (use_baked != 1) return 1.0;
    vec4 sc = bakedMatrix * vec4(wp + wn * (bakedTexel * 3.0), 1.0);
    if (any(isnan(sc)) || any(isinf(sc))) return 1.0; // the decal pass can rebuild a NaN position on box edges
    if (sc.x <= 0.0 || sc.x >= 1.0 || sc.y <= 0.0 || sc.y >= 1.0 || sc.z >= 1.0) return 1.0;
    float t = 1.0 / float(textureSize(bakedShadow, 0).x);
    float s = 0.0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
            s += textureLod(bakedShadow, vec3(sc.xy + vec2(x, y) * t, sc.z - 0.0003), 0.0); // no derivatives: safe after discard
    return s / 9.0;
}


void main(void){
    gColor = vec4(1.0);
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(depthMap, 0));
    float d = texture(depthMap, uv).r;
    if (d >= 1.0) return;                       // nothing drawn here
    vec4 p = invViewProj * vec4(uv * 2.0 - 1.0, d * 2.0 - 1.0, 1.0);
    p.xyz /= p.w;
    if (length(p.xz) > 165.0) return;           // sky dome, outside the ground
    vec3 n = texture(normalMap, uv).xyz;
    n = dot(n, n) > 0.01 ? normalize(n) : vec3(0.0, 1.0, 0.0);
    float lit = baked_shadow(p.xyz, n);
    // fade the shadow out under the fog, same fog as terrainShader (the fog is light between the
    // camera and the ground, so a shadow behind it must not darken it)
    float z = length(p.xyz);
    float height = sin(1.0 - ((p.y + 3.0) / 50.0) * (3.1415 / 2.0));
    float density = (gl_Fog.density * height) * 0.03;
    float fogFactor = clamp(exp2(-density * density * z * z * 1.442695), 0.0, 1.0);
    lit = mix(1.0, lit, fogFactor);
    gColor.rgb = vec3(mix(darkness, 1.0, lit));
}
