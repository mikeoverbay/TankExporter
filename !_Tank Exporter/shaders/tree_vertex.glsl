#version 330 compatibility
//tree_vertex.glsl
//Procedural war-zone trees (modTrees.vb). Vertices are in the tree's own space;
//'world' places the tree, the modelview holds only the camera.
//gl_Color.r = how burnt the bark is (0..1).

uniform mat4 world;

out vec3 v_Position;  // eye space
out vec3 v_Normal;    // eye space
out vec3 w_Normal;    // world space
out vec3 vertex;      // world space
out vec2 uv;
out float burnt;

void main(void){
    vec4 wp = world * gl_Vertex;
    vec3 wn = normalize(transpose(inverse(mat3(world))) * gl_Normal); // height and width scale apart
    vertex = wp.xyz;
    w_Normal = wn;
    v_Normal = normalize(gl_NormalMatrix * wn);
    v_Position = vec3(gl_ModelViewMatrix * wp);
    uv = gl_MultiTexCoord0.xy;
    burnt = gl_Color.r;
    gl_Position = gl_ModelViewProjectionMatrix * wp;
}
