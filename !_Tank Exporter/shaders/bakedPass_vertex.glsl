#version 330 compatibility
//bakedPass_vertex.glsl
//Full screen pass that lays the baked terrain + tree shadows (modBakedShadow.vb) over the terrain and decals.
//The quad is given in clip space; the modelview/projection still hold the camera, so their inverse
//turns depth back into world positions.
flat out mat4 invViewProj;

void main(void){
    invViewProj = inverse(gl_ModelViewProjectionMatrix);
    gl_Position = vec4(gl_Vertex.xy, 0.0, 1.0);
}
