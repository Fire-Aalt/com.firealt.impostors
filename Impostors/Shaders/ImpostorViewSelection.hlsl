#ifndef IMPOSTOR_VIEW_SELECTION
#define IMPOSTOR_VIEW_SELECTION

// View frame selection shared by the impostor shaders and ImpostorInstanceState.compute, so the per-vertex path and the
// per-instance state agree exactly. Pure functions without pipeline dependencies.

// Drops frames that contribute little, so most small trees read one view instead of three.
#define IMPOSTOR_FRAME_FOCUS .7

float2 HemiEncode(float3 d){d/=dot(abs(d),1);return float2(d.x+d.z,d.x-d.z)*.5+.5;}
float3 HemiDecode(float2 uv){float2 p=uv*2-1;float x=(p.x+p.y)*.5,z=(p.x-p.y)*.5;return normalize(float3(x,1-abs(x)-abs(z),z));}
void FrameBasis(float3 d,out float3 r,out float3 u){r=normalize(cross(d,abs(d.y)>.999?float3(0,0,1):float3(0,1,0)));u=cross(r,d);}

// A view frame's atlas mapping as three rows. A point x on the frame's plane, in object space, samples the atlas at
// float2(dot(x,u.xyz)+u.w,dot(x,v.xyz)+v.w); d.xyz is the frame's direction and d.w=dot(center,d), so a ray from o along
// r reaches the plane at t=(d.w-dot(o,d.xyz))/dot(r,d.xyz). Built per pixel from the rectangle, or once per frame into
// ImpostorInstanceState.compute's frame table.
struct ImpostorFrameRows{float4 u,v,d;};
ImpostorFrameRows ImpostorBuildFrameRows(float frame,float4 rect,float framesPerAxis,float3 center,float radius){
 float3 d=HemiDecode(float2(fmod(frame,framesPerAxis),floor(frame/framesPerAxis))/(framesPerAxis-1));
 float3 right,up;FrameBasis(d,right,up);
 float2 scale=rect.xy/(radius*2);float3 ru=right*scale.x,rv=up*scale.y;
 ImpostorFrameRows rows;
 rows.u=float4(ru,.5*rect.x+rect.z-dot(center,ru));rows.v=float4(rv,.5*rect.y+rect.w-dot(center,rv));
 rows.d=float4(d,dot(center,d));
 return rows;
}
float2 ImpostorFrameUV(ImpostorFrameRows rows,float3 x){return float2(dot(x,rows.u.xyz)+rows.u.w,dot(x,rows.v.xyz)+rows.v.w);}

// A selection is one triangle of the view grid: its lower-left cell and which half of that cell it covers (upper: 1 or
// 0). The half is a float rather than a bool, because DXC's SPIR-V legalization crashes on bool out parameters here.
float3 ImpostorCellFrames(float cell,float upper,float framesPerAxis)
{
 return upper>.5?float3(cell,cell+framesPerAxis+1,cell+framesPerAxis):float3(cell,cell+1,cell+framesPerAxis+1);
}

// The three captured views around a direction of the upper hemisphere: a grid cell, its half, and the position inside.
void ImpostorSelectCell(float3 direction,float framesPerAxis,out float cell,out float upper,out float2 fraction)
{
 direction.y=max(direction.y,0.00001);
 float2 grid=saturate(HemiEncode(direction))*(framesPerAxis-1);float2 corner=min(floor(grid),framesPerAxis-2);
 fraction=grid-corner;cell=corner.y*framesPerAxis+corner.x;upper=fraction.x<fraction.y?1:0;
}

// Barycentric weights of the three views of a selection.
float3 ImpostorCellWeights(float2 f,float upper){return upper>.5?float3(1-f.y,f.x,f.y-f.x):float3(1-f.x,f.x-f.y,f.y);}
// The inverse of ImpostorCellWeights for weights that sum to 1. A weight of exactly zero puts the fraction on the cell's
// edge, so it decodes to exactly zero and the view stays unsampled.
float2 ImpostorCellFraction(float3 w,float upper){
 if(upper>.5){float x=w.y;return float2(x,w.x==0?1:w.z==0?x:1-w.x);}
 float y=w.z==0?0:w.x==0&&w.y==0?1:w.z;
 return float2(w.x==0?1:w.y==0?y:1-w.x,y);
}
// The heaviest of three weights carries their sum; ties keep the first, like the fragment paths.
float3 ImpostorHeaviestFrame(float3 w){
 float total=w.x+w.y+w.z;
 return w.x>=w.y&&w.x>=w.z?float3(total,0,0):w.y>=w.z?float3(0,total,0):float3(0,0,total);
}

void ImpostorSelectFrames(float3 direction,float framesPerAxis,out float3 frames,out float3 weights)
{
 float cell,upper;float2 fraction;ImpostorSelectCell(direction,framesPerAxis,cell,upper,fraction);
 frames=ImpostorCellFrames(cell,upper,framesPerAxis);weights=ImpostorCellWeights(fraction,upper);
}

// Weights stay continuous as detail changes; the dominant frame always remains above zero.
float3 FocusViewFrames(float3 weights,float detail)
{
 float largest=max(weights.x,max(weights.y,weights.z));
 float3 focused=max(weights-largest*IMPOSTOR_FRAME_FOCUS*(1-detail),0);
 return focused/dot(focused,1);
}

// The Medium tier's detail from a screen height: 1 at the Medium transition, fading the view blend towards one view,
// 0 at the Low transition.
float ImpostorDetailFromHeight(float height,float medium,float low)
{
 return saturate((height-low)/max(medium-low,1e-6));
}

// One stable variation per instance, independent of camera and selected frame.
float ImpostorHueSeed(float3 positionWS)
{
 float3 hueSeed=frac(positionWS*.1031);
 hueSeed+=dot(hueSeed,hueSeed.yzx+33.33);
 return frac((hueSeed.x+hueSeed.y)*hueSeed.z);
}

// Instance state packing. A selection packs into 15 bits: grids have at most 128 x 128 views.
uint ImpostorPackCell(float cell,float upper){return ((uint)cell&16383u)|(upper>.5?16384u:0u);}
float ImpostorCellUpper(uint packed){return (packed&16384u)!=0?1:0;}
float3 ImpostorUnpackFrames(uint packed,float framesPerAxis){return ImpostorCellFrames(packed&16383u,ImpostorCellUpper(packed),framesPerAxis);}
uint ImpostorPackHalves(float low,float high){return f32tof16(low)|(f32tof16(high)<<16);}
float2 ImpostorUnpackHalves(uint packed){return float2(f16tof32(packed),f16tof32(packed>>16));}

#endif
