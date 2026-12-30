#version 450
layout(push_constant) uniform Scene { float yaw, pitch, aspect, palette; } s;
layout(location=0) out vec2 uv;
layout(location=1) out vec3 color;
void main(){
    int face=gl_VertexIndex/6;
    vec3 n=vec3(0); n[face/2]=(face%2==0)?1:-1;
    vec3 u=n.zxy, v=cross(n,u);
    const vec2 corners[6]=vec2[](vec2(-1,-1),vec2(1,-1),vec2(1,1),vec2(-1,-1),vec2(1,1),vec2(-1,1));
    uv=corners[gl_VertexIndex%6];
    float c=cos(s.yaw), b=sin(s.yaw), a=cos(s.pitch), d=sin(s.pitch);
    mat3 rot=mat3(1,0,0,0,a,d,0,-d,a)*mat3(c,0,-b,0,1,0,b,0,c);
    vec3 p=rot*(n+u*uv.x+v*uv.y);
    gl_Position=vec4(2.55*p.x/s.aspect,-2.55*p.y,1,5.4-p.z);
    vec3 tint=mix(vec3(.10,.83,.71),vec3(1,.39,.12),s.palette);
    color=tint*(.48+.52*max(0,dot(rot*n,normalize(vec3(-.4,.8,.5)))));
}
