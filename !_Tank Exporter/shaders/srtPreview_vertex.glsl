#version 330 compatibility
//srtPreview_vertex.glsl
//Tree browser preview (modSrtTrees.render_tree_preview): one SpeedTree part, model space = world space.
out vec3 n;
out vec2 uv;
void main(void){
    n = gl_Normal;
    uv = gl_MultiTexCoord0.xy;
    gl_Position = ftransform();
}
