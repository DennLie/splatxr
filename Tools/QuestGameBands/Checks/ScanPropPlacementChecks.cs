using System;
using UnityEngine;
using SplatXR.GameInput;
using P = SplatXR.GameInput.ScanPropPlacement;

namespace SplatXR.Tests
{
    public static class PlacementChecks
    {
        private static int checks;
        private static double time;
        private static readonly Vector3 Look = new Vector3(0,0,1);
        private static readonly Vector3 Eye = new Vector3(0,1.5f,0);

        static void Expect(bool value,string label)
        {
            if(!value)throw new Exception("placement "+label+" / "+checks);
            checks++;
        }
        static P.Item Body(float x,float z,float y=1f,float radius=.1f,float height=.5f,float yaw=0) =>
            new P.Item(new Vector3(x,y,z),radius,height,yaw);
        static P.Hand Hand(Vector3 point,float grip=0,float press=0,int buttons=0,Vector2 stick=default,
            ulong id=51,bool tracked=true,float clip=9f) =>
            new P.Hand(id,new Ray(Eye,point-Eye),grip,stick,press,buttons,tracked,clip);
        static P.Change Tick(P p, P.Hand right, P.Hand left=default,bool head=true,double dt=1.0/90)
        {
            time+=dt;
            return p.Step(time,head,Eye,left,right);
        }
        static P.Item Get(P p,int slot)
        {
            Expect(p.TryGet(slot,out var value),"missing "+slot);
            return value;
        }
        static bool Close(Vector3 a,Vector3 b) => (a-b).sqrMagnitude<1e-8f;
        static void Neutral(P p)
        {
            var n=Tick(p,Hand(Look));
            Expect(n==P.Change.None || n==P.Change.Ready,"idle");
        }
        static void Catalogue()
        {
            bool refused=false;
            try { new P(256); } catch(ArgumentOutOfRangeException) {refused=true;}
            Expect(refused,"capacity");
            var p=new P(5);
            Expect(p.Count==0 && p.Selected<0 && !p.Editing && !p.Draining,"initial");
            Expect(!p.TrySet(-1,Body(0,2)) && !p.TrySet(5,Body(0,2)) && !p.Remove(-1),"bad slot");
            Expect(!p.TrySet(0,default) && !p.TrySet(1,Body(float.NaN,2)) &&
                !p.TrySet(3,Body(0,2,yaw:float.PositiveInfinity)) && !p.TrySet(4,Body(0,2,height:-1)),"invalid dimensions");
            Expect(p.TrySet(4,Body(0,2)) && p.TrySet(1,Body(-.4f,1.3f)) && p.TrySet(3,Body(.4f,1.6f)),"three");
            Expect(!p.TrySet(2,Body(.01f,2.1f)) && p.Count==3,"overlap");
            Expect(!p.TrySet(1,Body(.45f,1.6f)) && Close(Get(p,1).Foot,Body(-.4f,1.3f).Foot),"failed replacement");
            Expect(p.TrySet(4,Body(0,2,yaw:370)) && p.Count==3 && Math.Abs(Get(p,4).Yaw-10)<.001f,"same slot");
            Expect(p.Remove(1) && !p.Remove(1) && p.Count==2 && !p.TryGet(1,out _),"remove");
            for(int i=1;i<=255;++i) {
                var bounded=new P(i);
                for(int j=0;j<i;++j)Expect(bounded.TrySet(j,Body(j*.25f,2)),"dense row");
                Expect(bounded.Count==i && !bounded.TrySet(i,Body(0,10)),"full");
            }
        }

        static void Hit()
        {
            var p=new P(6);
            Expect(p.TrySet(0,Body(0,2.3f)) && p.TrySet(5,Body(0,1.2f)) && p.TrySet(2,Body(.38f,1.2f)),"obstacles");
            var ray=new Ray(new Vector3(0,1.25f,0),Look);
            Expect(p.TryHit(ray,out int slot,out var point) && slot==5 && Math.Abs(point.z-1.10f)<.0001f,"front before back");
            Expect(!p.TryHit(ray,out _,out _,1.0f),"hidden by nearer room wall");
            Expect(!p.TryHit(default,out _,out _) && !p.TryHit(ray,out _,out _,float.NaN),"invalid ray");
            Expect(p.TryHit(new Ray(new Vector3(.38f,3,1.2f),Vector3.up*(-1)),out slot,out point) &&
                slot==2 && Math.Abs(point.y-1.5f)<.001f,"top");
            Expect(!p.TryHit(new Ray(new Vector3(.38f,1.501f,0),Look),out _,out _),"above cap");
            Expect(p.TryHit(new Ray(new Vector3(0,1.2f,1.2f),Look),out slot,out point) && slot==5 &&
                Math.Abs(point.z-1.2f)<.001f,"inside front");
            Expect(p.Remove(5) && p.TryHit(ray,out slot,out _) && slot==0,"revealed");
        }
        static void Edit()
        {
            var p=new P(8);
            var first=Body(0,1.4f);
            var second=Body(.52f,1.4f,.80f,.05f,.26f);
            var far=Body(-.8f,2.7f,.4f);
            Expect(p.TrySet(1,second) && p.TrySet(7,far),"install");
            Expect(!p.TryPreview(2,Body(0,.66f),Eye) && !p.TryPreview(2,Body(0,5),Eye),"comfort");
            Expect(p.TryPreview(2,first,Eye) && p.Editing && p.Count==3,"preview");
            var aim=first.Center;
            Expect(Tick(p,Hand(aim,1))==P.Change.None,"held on entry");
            Neutral(p);
            Expect(Tick(p,Hand(aim,1,1))==P.Change.Grabbed && p.Selected==2 && p.Held,"grip and trigger");
            Expect(!p.Remove(1) && !p.TrySet(2,first) && !p.TryPreview(6,far,Eye),"exclusive");
            for(int i=0;i<80;i++) {
                Tick(p,Hand(aim,1,1,stick:new Vector2(.48f,-.5f)));
                var value=Get(p,2);
                Expect(value.Foot.z>=.75f-.0001f && value.Foot.y>.799f,"bounds");
            }
            var after=Get(p,2);
            Expect(p.HeightLocked && Math.Abs(after.Foot.y-second.Foot.y)<.001f && after.Foot.z<1.38f && after.Yaw>1,"guide moved");
            Expect(Close(Get(p,1).Foot,second.Foot)&&Close(Get(p,7).Foot,far.Foot),"others stable");
            Expect(Tick(p,Hand(aim,1,0,P.Hand.Confirm))==P.Change.Blocked,"must release");
            Expect(Tick(p,Hand(aim))==P.Change.Released && !p.Held,"release");
            Expect(Tick(p,Hand(aim,buttons:P.Hand.Confirm))==P.Change.Confirmed && !p.Editing && p.Draining,"accept");
            Expect(Tick(p,Hand(aim,buttons:P.Hand.Confirm))==P.Change.None && p.Draining,"barrier");
            Expect(Tick(p,Hand(aim))==P.Change.Ready && !p.Draining,"ready");
            var saved=Get(p,2);
            aim=saved.Center;
            Neutral(p);
            Expect(Tick(p,Hand(aim,1,clip:.2f))==P.Change.Missed,"wall");
            Neutral(p);
            Expect(Tick(p,Hand(aim,1))==P.Change.Grabbed && p.Selected==2,"regrab");
            for(int i=0;i<30;i++)Tick(p,Hand(aim,1,stick:new Vector2(-1,1)));
            Expect(!Close(Get(p,2).Foot,saved.Foot),"moved");
            Expect(Tick(p,Hand(aim,1,buttons:P.Hand.Cancel))==P.Change.Cancelled,"back");
            Expect(Close(Get(p,2).Foot,saved.Foot) && Get(p,2).Yaw==saved.Yaw,"rollback");
            Neutral(p);
            Expect(p.TryPreview(2,Body(0,1.8f),Eye) && p.Cancel() && Close(Get(p,2).Foot,saved.Foot),"recall rollback");
            Neutral(p);
            Expect(p.TryPreview(3,Body(.6f,2.6f),Eye) && p.Count==4 && p.Cancel() && p.Count==3 && !p.TryGet(3,out _),"new rollback");
        }

        static void Tracking()
        {
            var p=new P(2);
            var item=Body(0,1.5f);
            var aim=item.Center;
            Expect(p.TrySet(1,item),"tracking setup");
            P.Hand L(float grip=0)=>Hand(aim,grip,id:60);
            Tick(p,Hand(aim),L());
            Expect(Tick(p,Hand(aim,1),L(1))==P.Change.Grabbed && p.RightHeld,"tie");
            Tick(p,Hand(aim,1),L());
            Expect(Tick(p,Hand(aim,1),L(1))==P.Change.Grabbed && !p.RightHeld,"left takeover");
            Expect(Tick(p,Hand(aim,1))==P.Change.Lost && !p.Held,"disconnect");
            Expect(Tick(p,Hand(aim,1))==P.Change.None,"no auto handover");
            Neutral(p);
            Expect(Tick(p,Hand(aim,1))==P.Change.Grabbed,"grab after loss");
            Expect(Tick(p,Hand(aim,1,id:56))==P.Change.Lost,"device change");
            Neutral(p);
            Tick(p,Hand(aim,1));
            Expect(Tick(p,Hand(aim,1),dt:.3)==P.Change.Lost,"time gap");
            Neutral(p);
            Tick(p,Hand(aim,1));
            Expect(Tick(p,Hand(aim,1),head:false)==P.Change.Lost,"tracking");
            Neutral(p);
            Tick(p,Hand(aim,1));
            Expect(Tick(p,Hand(aim,1,stick:new Vector2(float.NaN,0)))==P.Change.Lost,"NaN");
            Neutral(p);
            Tick(p,Hand(aim,1));
            Expect(Tick(p,Hand(new Vector3(3,1.4f,0),1))==P.Change.Lost,"teleport");
            Expect(p.Cancel() && Close(Get(p,1).Foot,item.Foot),"loss rollback");
        }

        static void Boundaries()
        {
            var p=new P(6);
            var active=Body(0,1.05f,radius:.085f);
            var contact=Body(0,1.47f,radius:.08f);
            var point=active.Center;
            Expect(p.TrySet(4,active) && p.TrySet(1,contact),"edge setup");
            Neutral(p);
            Tick(p,Hand(point,1));
            for(int i=0;i<110;++i)Tick(p,Hand(point,1,stick:new Vector2(0,1)));
            float z=Get(p,4).Foot.z;
            Expect(z>=1.30f && z<=1.3051f,"contact");
            for(int i=0;i<6;++i)Tick(p,Hand(point,1,stick:new Vector2(0,-1)));
            Expect(Get(p,4).Foot.z<z-.01f,"reverse immediately at contact");
            Expect(p.Cancel(),"rollback");
            Neutral(p);
            var inside=Body(0,.751f);
            Expect(p.TrySet(4,inside),"ring");
            point=inside.Center;
            Neutral(p);
            Tick(p,Hand(point,1));
            for(int i=0;i<110;++i) {
                var tip=point + new Vector3(.35f*(float)Math.Sin(.018*i),0,-.44f*(float)Math.Sin(.018*i));
                Tick(p,Hand(tip,1));
                var item=Get(p,4);
                Expect(item.Foot.x*item.Foot.x+item.Foot.z*item.Foot.z>=.562489f,"ring kept");
            }
            Expect(Get(p,4).Foot.x>.22f,"can slide sideways on the inner ring");
            Expect(p.Cancel(),"cancel tangential");
            Neutral(p);
            Expect(p.TrySet(4,active) && p.TrySet(1,Body(0,1.6f,.784f)),"alignment");
            point=active.Center;
            Neutral(p);
            Tick(p,Hand(point,1,1));
            for(int i=0;i<89;++i)Tick(p,Hand(point,1,1));
            Expect(Get(p,4).Foot.y==Get(p,1).Foot.y,"snap exactly to guide height");
            Tick(p,Hand(point,1,.48f));
            Expect(p.HeightLocked,"guide hysteresis");
            Tick(p,Hand(point,1,.33f));
            Expect(!p.HeightLocked,"guide release");
            Tick(p,Hand(point,1),head:false);
            Expect(Tick(p,Hand(point,buttons:P.Hand.Confirm))==P.Change.None && p.Editing,"no confirmation on resumed button");
            Neutral(p);
            Expect(Tick(p,Hand(point,buttons:P.Hand.Cancel))==P.Change.Cancelled,"deliberate cancel");
            Expect(Tick(p,default)==P.Change.None && p.Draining,"require a controller");
            Neutral(p);
            Expect(!p.Draining,"one idle sample");
        }

        static void Obstacles()
        {
            var p=new P(4);
            var active=Body(0,1.02f,radius:.03f);
            var aim=active.Center;
            Expect(p.TrySet(0,active) && p.TrySet(1,Body(0,1.38f,radius:.008f)) &&
                p.TrySet(2,Body(.37f,1.45f)) && p.TrySet(3,Body(-.4f,1.10f)),"install barriers");
            Neutral(p);
            Tick(p,Hand(aim,1));
            for(int i=0;i<60;++i) {
                Tick(p,Hand(aim,1,stick:new Vector2(0,1)),dt:.049);
                var a=Get(p,0);
                Expect(a.Foot.z<=1.3421f && a.Foot.z>=1.019f,"no tunnelling");
            }
            Expect(Get(p,0).Foot.z>1.25f,"use free depth");
            var last=Get(p,0).Foot;
            for(int i=0;i<2048;++i) {
                var target=aim+new Vector3(.88f*(float)Math.Sin(.017*i),.7f*(float)Math.Sin(.032*i),.34f*(float)Math.Sin(.017*i));
                Tick(p,Hand(target,1,stick:new Vector2(1,(float)Math.Sin(.043*i))));
                var a=Get(p,0);
                Expect((a.Foot-last).magnitude<=.0271f,"speed");
                last=a.Foot;
                for(int j=1;j<4;++j) {
                    var b=Get(p,j);
                    var d=b.Foot-a.Foot;
                    Expect(d.x*d.x+d.z*d.z+1e-6f >= (a.Radius+b.Radius)*(a.Radius+b.Radius),"spacing");
                }
            }
            Expect(p.Held && p.Cancel(),"held throughout");
        }
        public static int Run()
        {
            checks=0;time=0;
            Catalogue();Hit();Edit();Tracking();Obstacles();Boundaries();
            return checks;
        }
    }
}
