#version 330 compatibility
//srtPreview_fragment.glsl
//Tree browser preview: the part's _AM texture, leaf cards alpha tested and lit from both sides.
layout (location = 0) out vec4 fragColor;
uniform sampler2D colorMap;
uniform int foliage;      // 1 = leaf/frond cards
uniform int hasTexture;
uniform vec3 lightDir;    // world space, towards the light
in vec3 n;
in vec2 uv;
void main(void){
    vec4 c = hasTexture == 1 ? texture(colorMap, uv) : vec4(0.45, 0.4, 0.35, 1.0);
    if (foliage == 1 && c.a < 0.4) discard;
    vec3 N = length(n) > 0.0 ? normalize(n) : vec3(0.0, 1.0, 0.0);
    if (!gl_FrontFacing) N = -N;
    float d = max(dot(N, normalize(lightDir)), 0.0);
    if (foliage == 1) d = d * 0.6 + 0.4;   // thin leaves let light through
    fragColor = vec4(c.rgb * (0.38 + 0.8 * d), 1.0);
}
