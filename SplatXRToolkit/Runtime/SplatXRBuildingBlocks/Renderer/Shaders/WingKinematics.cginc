// Surface-relative motion shared by packed Gaussians and their optional
// attachments. xyz is a registered pivot in unscaled anchor space. Positive
// w is a fixed half extent for an object, negative w a room. Zero opts out.
#if defined(SXR_WING_DRAW) || (defined(SPLATXR_FIELD_ACTIVE) && (defined(SPLATXR_FIELD_CELLS) || defined(SPLATXR_FIELD_BURST) || defined(SPLATXR_FIELD_BAND)))
#ifndef SXR_WING_KINEMATICS
#define SXR_WING_KINEMATICS

float4 _SplatWingRoot;
static const float silkTau = 6.28318530718;
float silkSat(float x){return clamp(x,0.,1.);}
float3 silkUnit(float3 d){return d*rsqrt(max(1.e-10,dot(d,d)));}
float2 silkTurn(float2 x,float a){float s=sin(a),c=cos(a);return x*c+float2(-x.y,x.x)*s;}
float silkHeat(float4 a){return silkSat(dot(a,float4(.74,.53,.34,.23)));}
float silkSpan(float3 p){
    return _SplatWingRoot.w > 0. ? _SplatWingRoot.w : clamp(.318*length(p),.70,27.);
}
// Fade out the fixed 45 cm cap only on distant scenery in large rooms.
// Negative span is 0.318 times the reference depth, before material scale.
// Both paths use the same head-centred projection, even in stereo.
float silkLimit(float d, float eyeScale, float materialScale, float2 ndc)
{
    float normal = min(.09 * d, .45 / eyeScale);
    float met = d * eyeScale;
    float spanMetres = -_SplatWingRoot.w * abs(materialScale) * eyeScale;
    float gate = smoothstep(3.18, 7.632, spanMetres);
    gate *= smoothstep(21., 32., met);
    gate *= 1. - smoothstep(.67, .84, max(ndc.x, ndc.y));
    float high = min(.09 * d, (.045 * min(80., met)) / eyeScale);
    return lerp(normal, max(normal, high), gate);
}

float silkEase(float t){t=silkSat(t);return t*t*(3.-2.*t);}
float silkBurn(float3 q,float beat){
    // Left and right groups leave on staggered half bars. Continuous within a flower.
    float axis=.62*q.x+.46*q.y-.29*q.z;
    return frac(beat*.25-.141*axis-.054*length(q)+.052*sin(q.y*4.+q.z));
}
float3 silkVector(float3 q){
    float3 d=q+float3(.09,.045,-.125);
    d.y+=.35+.17*cos(3.1*q.x+2.7*q.z);
    d.z-=.18*cos(q.y*2.+q.x);
    return silkUnit(d);
}
void silkFold(float3 q,float4 a,float beat,out float3 local,out float3 target,out float2 spin,out float hinge,out float pose){
    if(_SplatWingRoot.w < 0.){
        // Two linked leaves share one rounded spine in registered scan space.
        float spoke=q.x+.13*q.y+.21*q.z;
        float throat=sqrt(spoke*spoke+.21);
        float side=spoke/throat;
        float run=.24*throat-.161*q.y+.056*q.z;
        float w=2.*frac(.25*beat-run+.18)-1.;
        float t=abs(w);
        float r=min(t,1.-t);
        float bevel=max(0.,1.-8.*r);
        float fold=(t<.5?1.:-1.)*(1.-2.*r-.125*bevel*bevel);
        float tilt=sign(w)*(1.-bevel);
        // The return stroke passes under the ridge instead of stopping flat.
        float roll=4.*w*(1.-t);
        float drive=.92+.05*a.x+.03*a.y;
        float3 lift=float3(.28*side,.462,-.175)*fold;
        float3 returnArc=float3(-.17,.085*side,.205*side)*roll;
        local=float3(0.,0.,0.);
        target=q+(lift+returnArc)*drive;
        spin=float2(-.21*tilt-.135*fold,.39*side*tilt)*drive;
        hinge=abs(fold);
        pose=.5+.56*fold;
    }else{
        // A diagonal break travels over columns. Lift and a second counter-rotation
        // are shared by all points in a column. The scan forms the visible faces.
        const float cells=13.;
        float3 k=floor(q*cells);
        float3 c=(k+.5)/cells;
        local=q-c;
        float row=floor(.55*k.x+.38*k.z);
        float rail=floor(.72*k.y+.3*k.z);
        float t=frac(.125*beat-.014*row+.010*rail+.025*cos(.31*rail+.27*row));
        float stage=silkEase((t-.038)/.225)-silkEase((t-.50)/.46);
        float turn=silkEase((t-.09)/.30)-silkEase((t-.47)/.41);
        float side=(2.*frac(.5*row))<.5?-1.:1.;
        float flare=sin(3.14159265*stage);
        float ridge=.5+.5*cos(.83*row-.5*rail+.78539816*beat);
        float chord=stage*(.40+.60*ridge);
        float3 n=silkUnit(float3(.57*sin(.63*row+.4*rail),.96,-.55-.35*cos(.6*rail)));
        float strength=.67+.19*a.x+.14*a.y;
        target=c+n*((.21*chord+.12*flare)*strength);
        target.x+=side*(.051*turn+.032*flare);
        target.z-=.095*turn*ridge+.044*flare;
        target.xy=silkTurn(target.xy,.28*turn*sin(.255*rail+.155*row));
        spin=float2(side*(1.46*turn+.25*flare),.58*stage*sin(.63*row+.1*rail));
        hinge=stage;
        pose=silkSat(.72*flare+.42*chord+.14*ridge*turn);
    }
}
float3 silkHinge(float3 v,float2 spin){v.yz=silkTurn(v.yz,spin.x);v.xy=silkTurn(v.xy,spin.y);return v;}
float3 silkPlate(float3 p,float3 v){
    float3 n=dot(p,p)>1.e-8?silkUnit(p):float3(0.,0.,1.);
    float3 q=(p-_SplatWingRoot.xyz)/silkSpan(p);
    float spoke=q.x+.13*q.y+.21*q.z;
    float side=spoke*rsqrt(spoke*spoke+.21);
    float3 axis=float3(.24*side,.0312*side-.161,.0504*side+.056);
    float3 y=cross(n,axis);
    y=silkUnit(dot(y,y)>.0001?y:cross(n,float3(0.,1.,0.)));
    return cross(y,n)*v.x+y*v.y+n*v.z;
}
// Use one fold for both displacement and the Gaussian's hinge rotation.
#if defined(SXR_WING_DRAW) && !defined(SXR_WING_COVER) && !defined(SXR_WING_FIRE) && !defined(SXR_WING_SILK)
#define SXR_WING_FOLD_SURFACE 1
float3 silkBendFold(float3 q,float4 a,float beat,out float4 detail,out float2 spin,out float edge){
    float3 d;
    float3 local,target;float hinge;
#else
float3 silkBendFold(float3 q,float4 a,float beat,out float4 detail,out float2 spin){
    float3 d;
    float3 local,target;float hinge,edge;
#endif
    silkFold(q,a,beat,local,target,spin,hinge,edge);
    if(_SplatWingRoot.w < 0.){
        float flare=.16*smoothstep(.32,.83,hinge)+.41*smoothstep(.61,.838,hinge);
        flare+=.43*smoothstep(.835,.874,hinge);
        detail=float4(0.,edge,flare,hinge);
        d=target-q;
    }else{
        d=target+silkHinge(local,spin)*(1.-.26*hinge)-q;
        detail=float4(.24*hinge,.17+.69*hinge,.17+.72*edge,hinge);
    }
    return d;
}
#if defined(SXR_WING_FOLD_SURFACE)
float3 silkBendFold(float3 q,float4 a,float beat,out float4 detail,out float2 spin){
    float edge;
    return silkBendFold(q,a,beat,detail,spin,edge);
}
#endif
float3 silkBend(int id,float3 q,float4 a,float beat,out float4 detail){
    float3 d=0.0;
    if(id==121){
        // A travelling, twisting sheet. Harmonics run along the fibre, not in screen space.
        float phase=silkTau*(.125*beat-.214*q.x+.086*q.y+.093*q.z);
        float song=silkTau*(.25*beat+.22*q.z+.15*q.y-.31*q.x);
        float twist=(.52+.22*a.y)*sin(phase)+(.065+.12*a.z)*sin(2.*song);
        float3 r=q;
        r.yz=silkTurn(q.yz,twist);
        r.xy=silkTurn(r.xy,.22*sin(phase+.93));
        r.z+=.19*sin(song+twist)+.055*cos(phase*3.+q.x);
        r.y+=.20*sin(phase+.17)+.126*cos(song+q.y*2.);
        r.x+=.10*cos(phase-.91)+.076*sin(song+twist);
        float vein=.5+.5*cos(song*.5+q.z*3.+twist);
        float light=pow(.5+.5*sin(2.*song+5.*q.y+twist),5.);
        detail=float4(.08+.06*vein,vein,.29+.64*light,.0);
        d=r-q;
    }else if(id==7){
        float2 spin;
        d=silkBendFold(q,a,beat,detail,spin);
    }else{
        float t=silkBurn(q,beat);
        float arm=silkEase(t/.213)*(1.-silkEase((t-.21)/.094));
        float release=silkEase((t-.20)/.16);
        float returnToRest=1.-silkEase((t-.32)/.62);
        float sail=release*returnToRest;
        float3 n=silkVector(q);
        float3 r=n;
        r.xy=silkTurn(r.xy,(sail*.64-.13*arm)*sin(q.z*2.7+q.y*1.5));
        float fan=cos(4.5*q.x+3.1*q.y-2.6*q.z);
        d=r*(sail*(.25+.14*a.x+.09*fan)-arm*.115);
        d.y+=sail*(.19-.53*t*t)+.112*arm;
        d.x+=sail*.075*sin(5.*t+q.y);
        float fire=exp(-abs(t-.285)*14.);
        detail=float4(.40*sail,.19+.57*sail,.10+.55*sail+.54*fire,fire);
    }
    return d;
}
float silkDrive(float4 a){
    float drive=smoothstep(.004,.20,silkHeat(a))*(.60+.40*silkHeat(a));
#if defined(SPLATXR_FIELD_CELLS) || (defined(SXR_WING_DRAW) && !defined(SXR_WING_FIRE) && !defined(SXR_WING_SILK))
    if(_SplatWingRoot.w<0.){
        // Sustained colour opens the leaves. An onset alone gives a small nudge.
        float sustain=dot(a,float4(.265,.67,.81,.033));
        drive=smoothstep(.004,.247,sustain)*(.78+.22*sqrt(silkHeat(a)));
    }
#endif
    return drive;
}
float3 silkOffset(int id,float3 p,float4 a,float beat,float mag,float room,out float4 mat){
    float unit=silkSpan(p);
    float3 q=(p-_SplatWingRoot.xyz)/unit;
    float3 d=silkBend(id,q,a,beat,mat)*unit;
    float cap=min(.48*unit,max(room,0.));
    return d*min(1.,cap*rsqrt(1.e-10+dot(d,d)))*mag;
}
float3 silkPigment(int id, float3 base, float4 mat, float strength){
    float l=dot(base,float3(.25,.65,.1));
    float hot=silkSat(mat.z);
    float3 c=0.;
    if(id==121){
        float3 tone=lerp(float3(.031,.28,.46),float3(.69,.09,.19),smoothstep(.2,.8,mat.y));
        c=base*(.31+.30*hot)+tone*(.06+1.02*l)*hot+.009*hot;
    }else if(id==22){
        c=base*(.28+.47*hot)+lerp(float3(.055,.014,.15),float3(1.,.207,.008),hot)*(.08+.56*l)*hot;
        c+=float3(.52,.095,.013)*mat.w*mat.w;
    }else{
        float3 ink=lerp(float3(.045,.15,.29),float3(.55,.28,.136),mat.y);
        c=base*(.44+.48*hot)+ink*(.18+1.1*l)*hot;
        if(id==7 && _SplatWingRoot.w < 0.){
            // Heat lives on the two physical creases. The open faces retain scan colour.
            float ridge=smoothstep(.28,.72,mat.y);
            float3 rim=lerp(float3(.12,.07,1.),float3(1.,.012,.195),ridge);
            float3 core=lerp(float3(.08,.95,1.),float3(1.,.54,.065),ridge);
            float3 arc=lerp(rim,core,smoothstep(.31,.77,hot));
            arc+=float3(.56,.48,.31)*smoothstep(.82,.99,hot);
            c=base*(1.-.64*hot)+arc*(hot*(.80+.20*l));
        }
    }
    return lerp(base,clamp(c,0.,1.),silkSat(strength));
}

#if !defined(SXR_WING_DRAW)
#if defined(SPLATXR_FIELD_CELLS)
    #define SXR_WING_PROGRAM 7
    #define SXR_WING_SLOT 0
#elif defined(SPLATXR_FIELD_BURST)
    #define SXR_WING_PROGRAM 22
    #define SXR_WING_SLOT 3
#else
    #define SXR_WING_PROGRAM 121
    #define SXR_WING_SLOT 0
#endif

// The CPU owns the default palette. Match the exact choice used by the
// optional surface layer, including very small authored color changes.
float _SplatWingUsePalette;
#endif
#endif
#endif
