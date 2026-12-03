#version 330 compatibility
//groundShader_fragment.glsl
//Ground built from World of Tanks terrain tiles (maps/landscape/00_AllTerrain3_tiles), see modGround.vb.
//  AM: rgb = albedo, a = height mask      NM: g/a = normal x/y, b = ambient occlusion
//Layers are weighted per vertex (gl_Color) and then height blended with the AM alpha,
//like the game's terrain2 shader. Lighting, fog and the G-buffer outputs match terrainShader,
//so decals, the fog pass and shadows work the same.
layout (location = 0) out vec4 gColor;
layout (location = 1) out vec4 gNormal;
layout (location = 2) out vec4 gFog;
layout (location = 3) out vec4 surface_normal;

uniform sampler2D shadowMap;
uniform sampler2D gradientLU; // non-linear value look up
uniform sampler2D noise;      // clouds
uniform sampler2D amMap[6];
uniform sampler2D nmMap[6];
uniform float layerScale[6]; // texture repeats per metre (WoT layer projection)
uniform float layerRot[6];   // rotation of each layer's projection, radians

uniform vec3 camPosition;
uniform int use_shadow;
uniform float shift;      // fog animation

in vec3 v_Position;
in vec3 v_Normal;
in vec3 w_Normal;
in vec3 vertex;
in vec4 weights;
in vec2 weights2;
in float l_dist;
const float PI = 3.1415927;

vec3 correction(vec3 color_in){
    const float exposure = 1.6;
    return vec3(1.0) - exp(-color_in * exposure);
}

vec2 layer_uv(float scale, float rot){
    float c = cos(rot), s = sin(rot);
    vec2 p = vertex.xz;
    return vec2(c * p.x - s * p.y, s * p.x + c * p.y) * scale;
}

// Albedo + height. Far away a second, larger copy of the tile is mixed in to hide the repetition.
vec4 sample_am(sampler2D t, vec2 uv, float far){
    vec4 a = texture(t, uv);
    if (far > 0.0) a = mix(a, texture(t, uv * 0.29 + vec2(0.37, 0.71)), far * 0.5);
    return a;
}

// Tangent-space normal (x, y in the tile's own axes, z up) + ambient occlusion in w.
vec4 sample_nm(sampler2D t, vec2 uv, float rot){
    vec4 s = texture(t, uv);
    vec3 n;
    n.xy = s.ga * 2.0 - 1.0;
    n.z = sqrt(1.0 - clamp(dot(n.xy, n.xy), 0.0, 1.0));
    n.x *= -1.0;
    // rotate back from the tile's axes to world x/z
    float c = cos(rot), si = sin(rot);
    n.xy = vec2(c * n.x + si * n.y, -si * n.x + c * n.y);
    return vec4(n, s.b);
}

//===========================================================
void main(void){
    vec2 time = vec2(float(shift));
    vec3 ambient;
    float falloff = 0.0;
    float zone = 120.0;
    float z_start = 60.0;
    float curve = 0.0;
    float alpha = 1.0;
    //=========================================================
    float dist = length(vertex.xz);
    if (dist > 150.0) {
        float h = 1.0 - vertex.y / 30.0;
        alpha = sin(h * (PI / 2));
    }
    if (dist > z_start){
        float d = (dist - z_start) / zone;
        curve = texture2D(gradientLU, vec2(1.0 - d - 0.01, 0.5)).r;
        if (zone + z_start < dist + 1.0) curve = 1.0 - texture2D(gradientLU, vec2(0.0, 0.5)).r;
    }
    //=========================================================
    float y_fog = 0.0;
    float y_fog2 = 0.0;
    float range = 3.0;
    float y = vertex.y;
    if (y < 0.0){
        if (y > -range) y_fog = abs(y / range);
        y_fog2 = y_fog * 0.5;
    }
    y_fog *= texture2D(noise, (vertex.xz / 15.0) + time).r * 1.5;
    y_fog = clamp(y_fog + y_fog2, 0.0, 1.0) * 0.9;

    //=========================================================
    // Layers (constant indices: sampler arrays can't be indexed by a loop variable in GLSL 3.30)
    float far = smoothstep(25.0, 90.0, length(v_Position));
    float w[6] = float[6](weights.x, weights.y, weights.z, weights.w, weights2.x, weights2.y);
    vec4 c[6];
    vec4 nn[6];
#define LAYER(i) { vec2 uv = layer_uv(layerScale[i], layerRot[i]); c[i] = sample_am(amMap[i], uv, far); nn[i] = sample_nm(nmMap[i], uv, layerRot[i]); }
    LAYER(0) LAYER(1) LAYER(2) LAYER(3) LAYER(4) LAYER(5)

    // height blend: the tile with the higher height mask wins at the borders between layers
    float s[6];
    float m = 0.0;
    for (int i = 0; i < 6; i++) {
        float wi = max(w[i], 0.0);
        s[i] = wi + c[i].a * 0.5 * clamp(wi * 4.0, 0.0, 1.0);
        m = max(m, s[i]);
    }
    m -= 0.2;
    float bsum = 0.0;
    vec3 color = vec3(0.0);
    vec4 tn = vec4(0.0);
    for (int i = 0; i < 6; i++) {
        float b = max(s[i] - m, 0.0);
        bsum += b;
        color += c[i].rgb * b;
        tn += nn[i] * b;
    }
    color /= max(bsum, 0.0001);
    tn /= max(bsum, 0.0001);

    // large-scale brightness variation so the ground doesn't look printed
    float vary = texture2D(noise, vertex.xz / 97.0).r;
    color *= mix(0.82, 1.12, vary);
    color *= mix(1.0, tn.w, 0.6); // ambient occlusion

    //=========================================================
    // normal: ground normal (world) perturbed by the tiles, then to eye space for the lights
    vec3 N = normalize(w_Normal);
    vec3 T = normalize(vec3(1.0, 0.0, 0.0) - N * N.x);
    vec3 B = cross(T, N);
    vec3 wn = normalize(T * tn.x + B * tn.y + N * max(tn.z, 0.05));
    vec3 n = normalize(gl_NormalMatrix * wn);

    //=========================================================
    float shadow = 1.0;
    if (use_shadow == 1 && l_dist < 12.0) shadow = texelFetch(shadowMap, ivec2(gl_FragCoord.xy), 0).r;
    color *= shadow;

    vec3 v = normalize(-v_Position); // eye space: camera at the origin
    vec3 r = normalize(reflect(-v, n));

    vec3 sum = vec3(0.0);
    float NdotL;
    vec3 spec;
    for (int i = 0; i < 2; i++){
        vec3 u_LightDirection = gl_LightSource[0].position.xyz + vec3(0.0, i * 25.0, 0.0);
        vec3 l = normalize(u_LightDirection - v_Position);

        float len = length(v_Position - u_LightDirection);
        float d = 5000;
        if (len < d) { falloff = 1.0 - (len / d); }

        spec = vec3(1.0) * pow(max(dot(r, l), 0.0), 4.0) * falloff * 0.030;
        NdotL = clamp(dot(n, l), 0.0, 1.0);
        ambient = (color.rgb - (color.rgb * vec3(NdotL))) * falloff * 0.045;
        sum += color.rgb * NdotL;
        sum += spec;
    }
    gColor.rgb = correction(sum + ambient + (vec3(y_fog) * vec3(0.5, 0.5, 0.45))) * 0.8;
    gColor.rgb *= (vec3(1.0 - curve));
    //==========================================================================
    // FOG: distance from camera and height above the ground
    float z = length(vertex);
    float height = sin(1.0 - ((vertex.y + 3.0) / 50.0) * (3.1415 / 2.0));
    const float LOG2 = 1.442695;
    float density = (gl_Fog.density * height) * 0.03;
    float fogFactor = exp2(-density * density * z * z * LOG2);
    fogFactor = clamp(fogFactor, 0.0, 1.0);
    y_fog *= 0.3;
    vec4 fog_color = vec4(0.35) + vec4(vec3(y_fog), 1.0);
    gFog.rgb = vec3(y_fog);
    gFog.rgb *= (vec3(1.0 - curve));
    gFog.a = 1.0;
    gColor = mix(fog_color * falloff, gColor, fogFactor);

    gColor.a = alpha;

    gNormal.xyz = w_Normal; // the decal shader needs this
    gNormal.a = 1.0;
    surface_normal.xyz = v_Normal;
    surface_normal.a = 1.0;
}
