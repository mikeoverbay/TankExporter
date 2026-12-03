#version 130
//groundShader_vertex.glsl
//Ground built from World of Tanks terrain tiles (see modGround.vb).
//gl_Color carries the blend weights of layers 0..3, gl_MultiTexCoord1.xy those of layers 4..5.

out vec3 v_Position;   // eye space
out vec3 v_Normal;     // eye space
out vec3 w_Normal;     // world space
out vec3 vertex;       // world space
out vec4 weights;
out vec2 weights2;
out float l_dist;      // used to clip the shadow map
void main(void){
    weights = gl_Color;
    weights2 = gl_MultiTexCoord1.xy;
    vertex = gl_Vertex.xyz;
    v_Normal = gl_NormalMatrix * gl_Normal;
    w_Normal = gl_Normal;
    v_Position = vec3(gl_ModelViewMatrix * gl_Vertex);
    l_dist = length(gl_Vertex.xz);
    gl_Position = ftransform();
}
