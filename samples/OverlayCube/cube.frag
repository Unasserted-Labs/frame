#version 450
layout(location=0) in vec2 uv;
layout(location=1) in vec3 color;
layout(location=0) out vec4 pixel;
void main(){
    float edge=smoothstep(.965,.985,max(abs(uv.x),abs(uv.y)));
    pixel=vec4(mix(color,vec3(.84,1,1),edge*.8),1);
}
