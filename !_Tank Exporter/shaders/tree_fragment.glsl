#version 330 compatibility
//tree_fragment.glsl
//Procedural war-zone trees (modTrees.vb), textured with the game's SpeedTree textures.
//  mode 0 = bark tubes: dry bark mixed to burnt bark by 'burnt'
//  mode 1 = leaf/frond cards from an atlas; alpha cut-out
//  mode 2 = opaque bark (placed SpeedTree trunks), the texture in atlasAM
//Lighting, the rim fade and fog match terrainShader, and the G-buffer outputs are the same.
layout (location = 0) out vec4 gColor;
layout (location = 1) out vec4 gNormal;
layout (location = 2) out vec4 gFog;
layout (location = 3) out vec4 surface_normal;

uniform sampler2D barkDryAM;
uniform sampler2D barkDryNM;
uniform sampler2D barkBurntAM;
uniform sampler2D barkBurntNM;
uniform sampler2D atlasAM;
uniform sampler2D gradientLU; // non-linear value look up
uniform sampler2D noise;      // clouds
uniform int mode;
uniform float shift;          // fog animation
uniform vec3 camPosition;

in vec3 v_Position;
in vec3 v_Normal;
in vec3 w_Normal;
in vec3 vertex;
in vec2 uv;
in float burnt;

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

vec3 correction(vec3 color_in){
    const float exposure = 1.6;
    return vec3(1.0) - exp(-color_in * exposure);
}

// tangent-space bark normal (G/A = x/y) to eye space, tangent frame from screen derivatives
vec3 bark_normal(vec3 ng, vec4 s){
    vec3 tn;
    tn.xy = s.ga * 2.0 - 1.0;
    tn.z = sqrt(1.0 - clamp(dot(tn.xy, tn.xy), 0.0, 1.0));
    tn.x *= -1.0;
    vec3 pos_dx = dFdx(v_Position);
    vec3 pos_dy = dFdy(v_Position);
    vec2 tex_dx = dFdx(uv);
    vec2 tex_dy = dFdy(uv);
    float det = tex_dx.s * tex_dy.t - tex_dy.s * tex_dx.t;
    if (abs(det) < 1e-10) return ng;
    vec3 t = (tex_dy.t * pos_dx - tex_dx.t * pos_dy) / det;
    t = t - ng * dot(ng, t);
    if (dot(t, t) < 1e-12) return ng;
    t = normalize(t);
    vec3 b = normalize(cross(ng, t));
    return normalize(mat3(t, b, ng) * mix(vec3(0.0, 0.0, 1.0), tn, 0.8));
}

void main(void){
    vec3 ng = normalize(v_Normal);
    if (!gl_FrontFacing) ng = -ng;
    vec3 color;
    vec3 n;
    float wrap = 0.0;
    if (mode == 0){
        // uv.y is laid out for a 1:8 texture (burnt bark); the dry bark is 1:16
        vec2 duv = uv * vec2(1.0, 0.5);
        vec4 dry = texture(barkDryAM, duv);
        vec4 brn = texture(barkBurntAM, uv);
        color = mix(dry.rgb * 0.8, brn.rgb * 0.45, burnt);
        vec4 s = mix(texture(barkDryNM, duv), texture(barkBurntNM, uv), burnt);
        n = bark_normal(ng, s);
    } else if (mode == 2) {
        color = texture(atlasAM, uv).rgb;
        n = ng;
    } else {
        vec4 c = texture(atlasAM, uv);
        // thin twigs lose alpha in the small mip levels: boost alpha with the mip level so they don't break up
        vec2 ts = vec2(textureSize(atlasAM, 0));
        vec2 dx = dFdx(uv * ts), dy = dFdy(uv * ts);
        float lod = max(0.0, 0.5 * log2(max(dot(dx, dx), dot(dy, dy))));
        if (c.a * (1.0 + lod * 0.45) < 0.45) discard;
        color = c.rgb * mix(1.0, 0.22, burnt);
        n = ng;
        wrap = 0.45; // thin twigs: light comes through
    }

    vec3 wn = normalize(gl_FrontFacing ? w_Normal : -w_Normal);
    color *= mix(0.42, 1.0, baked_shadow(vertex, wn));

    //=========================================================
    // rim fade and ground mist, the same as terrainShader
    vec2 time = vec2(shift);
    float zone = 120.0;
    float z_start = 60.0;
    float curve = 0.0;
    float dist = length(vertex.xz);
    if (dist > z_start){
        float d = (dist - z_start) / zone;
        curve = texture2D(gradientLU, vec2(1.0 - d - 0.01, 0.5)).r;
        if (zone + z_start < dist + 1.0) curve = 1.0 - texture2D(gradientLU, vec2(0.0, 0.5)).r;
    }
    float y_fog = 0.0;
    float y_fog2 = 0.0;
    float range = 3.0;
    if (vertex.y < 0.0){
        if (vertex.y > -range) y_fog = abs(vertex.y / range);
        y_fog2 = y_fog * 0.5;
    }
    y_fog *= texture2D(noise, (vertex.xz / 15.0) + time).r * 1.5;
    y_fog = clamp(y_fog + y_fog2, 0.0, 1.0) * 0.9;

    //=========================================================
    vec3 v = normalize(-v_Position);
    vec3 r = normalize(reflect(-v, n));
    vec3 sum = vec3(0.0);
    vec3 ambient = vec3(0.0);
    float falloff = 0.0;
    for (int i = 0; i < 2; i++){
        vec3 u_LightDirection = gl_LightSource[0].position.xyz + vec3(0.0, i * 25.0, 0.0);
        vec3 l = normalize(u_LightDirection - v_Position);
        float len = length(v_Position - u_LightDirection);
        float d = 5000.0;
        if (len < d) { falloff = 1.0 - (len / d); }
        vec3 spec = vec3(1.0) * pow(max(dot(r, l), 0.0), 4.0) * falloff * 0.015 * (1.0 - burnt);
        float NdotL = clamp((dot(n, l) + wrap) / (1.0 + wrap), 0.0, 1.0);
        ambient = (color - color * vec3(NdotL)) * falloff * 0.12;
        sum += color * NdotL;
        sum += spec;
    }
    gColor.rgb = correction(sum + ambient + (vec3(y_fog) * vec3(0.5, 0.5, 0.45))) * 0.8;
    gColor.rgb *= vec3(1.0 - curve);

    //=========================================================
    float z = length(vertex);
    float height = sin(1.0 - ((vertex.y + 3.0) / 50.0) * (3.1415 / 2.0));
    const float LOG2 = 1.442695;
    float density = (gl_Fog.density * height) * 0.03;
    float fogFactor = clamp(exp2(-density * density * z * z * LOG2), 0.0, 1.0);
    y_fog *= 0.3;
    vec4 fog_color = vec4(0.35) + vec4(vec3(y_fog), 1.0);
    gFog.rgb = vec3(y_fog) * vec3(1.0 - curve);
    gFog.a = 1.0;
    gColor = mix(fog_color * falloff, gColor, fogFactor);
    gColor.a = 1.0;

    gNormal.xyz = gl_FrontFacing ? w_Normal : -w_Normal;
    gNormal.a = 1.0;
    surface_normal.xyz = ng;
}
