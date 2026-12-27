using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SplatXR.GameInput;

internal static class MeterChecks
{
    static int checks;
    static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
        ++checks;
    }

    // Numeric vectors only. Interleaved anti-phase channels must not cancel.
    static List<SplatBandMeter.Packet> Step(int hz, int channels, int[] blocks)
    {
        var meter = new SplatBandMeter(hz);
        var list = new List<SplatBandMeter.Packet>();
        int cursor = 0, index = 0;
        while (cursor < hz)
        {
            int n = Math.Min(blocks[index++ % blocks.Length], hz - cursor);
            var data = new float[n * channels];
            for (int j = 0; j < n; ++j)
            {
                int k = cursor + j;
                float px = k < hz/8 || k > hz*3/4 ? 0f : k < hz/3 ? .31f : k < hz/2 ? -.19f : .07f;
                for (int c = 0; c < channels; ++c) data[j*channels+c] = (c&1)==0 ? px : -px;
            }
            var input = (float[])data.Clone();
            cursor += n;
            meter.Process(data, channels, cursor / (double)hz);
            Check(data.AsSpan().SequenceEqual(input), "mutated game input");
            while (meter.TryTake(out var sample)) list.Add(sample);
        }
        Check(list.Count == 200 && meter.Dropped == 0, "packet count");
        for (int k = 0; k < list.Count; k++)
        {
            var p = list[k];
            double t = (long)(k+1)*hz/200 / (double)hz;
            double Center(int window) => (t+Math.Floor((k+1-window)*hz/200.0)/hz)*.5;
            Check(Math.Abs(p.BassTime - Center(4)) < 1e-10 && Math.Abs(p.DetailTime-Center(2)) < 1e-10, "stamp");
            Check(p.Low >= 0 && p.Mid >= 0 && p.High >= 0 && float.IsFinite(p.Low+p.Mid+p.High), "invalid RMS");
        }
        Check(Math.Abs(list[55].Low - .31) < .00001 && list[55].Mid<.00001 && list[55].High<.00001, "DC");
        Check(list[25].High>.002 && list[25].Mid>.005, "step not captured");
        return list;
    }

    static void BlockIndependence()
    {
        foreach (int hz in new[] {44100,48000,88200,96000,32000,22050,11025,8000,192000})
        {
            var reference = Step(hz, 1, new[]{1200});
            foreach (var run in new[] {Step(hz,2,new[]{192}),Step(hz,4,new[]{64,256,512,1024,176,3})})
                for (int k = 0; k < 200; ++k)
                {
                    var r = reference[k]; var a = run[k];
                    Check(Math.Abs(r.Low-a.Low)+Math.Abs(r.Mid-a.Mid)+Math.Abs(r.High-a.High) < 1e-6f, "block/channel dependence");
                }
            Console.WriteLine($"PASS size and phase {hz}Hz, 200/s");
        }
    }

    static void Degenerate()
    {
        var meter = new SplatBandMeter(48000);
        meter.Process(null,2,0);
        meter.Process(new float[17],2,0);
        meter.Process(new float[480],0,0);
        meter.Process(new float[480],32,0);
        meter.Process(new float[480],2,double.NaN);
        Check(!meter.TryTake(out _) && meter.Rejected==5,"invalid callbacks");
        var bad = new float[480];
        bad[0]=float.NaN;bad[1]=float.PositiveInfinity;bad[2]=float.NegativeInfinity;
        meter.Process(bad,2,1);
        Check(meter.TryTake(out var item) && item.Low+item.Mid+item.High==0,"float sanitization");
        Array.Fill(bad,1);
        meter.Process(bad,2,2);
        while (meter.TryTake(out _)) {}
        meter.Process(new float[240],1,2.005);
        Check(meter.TryTake(out item) && item.Low+item.Mid+item.High==0,"channel history");
        var quiet = new float[240];
        for (int i=0;i<101;i++) meter.Process(quiet,1,3+i*.005);
        Check(meter.Dropped==37,"bounded queue");
        for (int i=0;i<64;i++)
            Check(meter.TryTake(out item) && Math.Abs(item.DetailTime-(3+i*.005-.005))<1e-9, "queue overwrote unread entry");
        Check(!meter.TryTake(out _),"queue drained");
        meter.Process(quiet,1,4.0);
        Check(meter.TryTake(out item) && Math.Abs(item.DetailTime-3.995)<1e-9,"queue recovery");
        var spike=new SplatBandMeter(48000);
        var extreme=new float[1920];Array.Fill(extreme,float.MaxValue);
        spike.Process(extreme,2,1.0);
        while(spike.TryTake(out var sample)) Check(sample.Low<=10 && sample.Mid<=10 && sample.High<=10,"unbounded input");
        Console.WriteLine("PASS invalid, changed channels, overflow and recovery");
    }

    static void Interruptions()
    {
        foreach (int hz in new[]{44100,48000})
        {
            var meter=new SplatBandMeter(hz);
            int window=hz/50;
            var old=new float[window];
            Array.Fill(old,1f);
            meter.Process(old,1,.02);
            meter.Process(new float[hz/200],1,5);
            Check(meter.TryTake(out var p) && p.Low+p.Mid+p.High==0 && p.DetailTime>4.9,"gap replayed an old peak");
            Check(!meter.TryTake(out _),"abandoned generation");
            var part=new float[hz/200-1]; Array.Fill(part,1f);
            meter.Process(part,1,6);
            meter.Process(null,1,6.001);
            meter.Process(new float[1],1,6.002);
            Check(!meter.TryTake(out _),"invalid block joined two unrelated halves");
            meter.Process(old,1,6.022);
            meter.Process(new float[2*window],2,6.042);
            int actual=0;
            while(meter.TryTake(out var next))
            {
                ++actual;
                Check(next.Low+next.Mid+next.High==0 && next.DetailTime>6.020,"stale channel layout");
            }
            Check(actual==4,"fresh packet count");
            meter.Process(old,1,9);
            meter.Process(new float[window],1,2);
            Check(meter.TryTake(out var reset) && reset.Low+reset.Mid+reset.High==0,"backwards clock");
            var jitter=new SplatBandMeter(hz);
            jitter.Process(new float[1024],1,1);
            jitter.Process(new float[1024],1,1.001);
            int packets=0;
            while(jitter.TryTake(out var frame))
            {
                Check(frame.DetailTime<=1.001 && frame.DetailTime>.96 && frame.BassTime<frame.DetailTime,"batched callback date");
                packets++;
            }
            Check(packets==2048*200/hz,"unexpected jitter drop");
        }
        Console.WriteLine("PASS short reads, format switches, invalid blocks, discontinuities and jitter");
    }

    static void Costs()
    {
        var meter=new SplatBandMeter(48000);
        var data=new float[384];
        data[19]=.12f;
        long[] samples=new long[5000];
        for(int i=0;i<500;i++){meter.Process(data,2,i*.004); while(meter.TryTake(out _)){}}
        long t0=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<samples.Length;i++)
        {
            long start=Stopwatch.GetTimestamp();
            meter.Process(data,2,2+i*.004);
            while(meter.TryTake(out _)){}
            samples[i]=Stopwatch.GetTimestamp()-start;
        }
        long bytes=GC.GetAllocatedBytesForCurrentThread()-t0;
        Array.Sort(samples);
        double us=1e6/Stopwatch.Frequency;
        Check(bytes==0 && meter.Dropped==0,"allocations or overflow");
        Console.WriteLine($"PASS allocation {bytes}, PC 192 frames stereo, us p50={samples[2499]*us:F2} p99={samples[4949]*us:F2}");
    }

    static void AlternatingBatches()
    {
        const int slots=31, batches=320, count=slots*batches;
        var block=new float[480];
        var expected=new SplatBandMeter.Packet[count];
        var meter=new SplatBandMeter(48000);
        var refMeter=new SplatBandMeter(48000);
        var watchdog=Stopwatch.StartNew();
        void Send(SplatBandMeter m,int n)
        {
            Array.Fill(block,(n%17)*.025f);
            block[47]=((n%31)-15)*.01f;
            m.Process(block,2,(n+1)*.005);
        }
        for(int i=0;i<count;i++)
        {
            Send(refMeter,i);
            Check(refMeter.TryTake(out expected[i]),"baseline");
        }
        int ack=0;
        var producer=new Thread(()=>{
            for(int b=0;b<batches;b++)
            {
                while(Volatile.Read(ref ack)!=b)
                {
                    if(watchdog.ElapsedMilliseconds>10000)return;
                    Thread.Yield();
                }
                for(int i=0;i<slots;i++)Send(meter,b*slots+i);
            }
        });
        producer.IsBackground=true;
        producer.Start();
        for(int k=0;k<count;k++)
        {
            SplatBandMeter.Packet p;
            while(!meter.TryTake(out p))
            {
                Check(watchdog.ElapsedMilliseconds<=10000,"stalled reader");
                Thread.Yield();
            }
            var q=expected[k];
            Check(q.Low==p.Low && q.Mid==p.Mid && q.High==p.High &&
                q.BassTime==p.BassTime && q.DetailTime==p.DetailTime, "torn or reordered packet "+k);
            if((k+1)%slots==0)Volatile.Write(ref ack,(k+1)/slots);
        }
        Check(producer.Join(2500) && meter.Dropped==0 && !meter.TryTake(out _), "ordered delivery");
        Console.WriteLine($"PASS {count} changing packets through {count/65} full wraps without loss");
    }

    static void Parallel()
    {
        var meter=new SplatBandMeter(48000);
        var watchdog=Stopwatch.StartNew();
        int ready=0,done=0,received=0;
        var block=new float[480]; Array.Fill(block,.125f);
        const int count=10000;
        var producer=new Thread(()=>{
            while(Volatile.Read(ref ready)==0)Thread.Yield();
            for(int i=0;i<count;++i)meter.Process(block,2,(i+1)*.005);
            Volatile.Write(ref done,1);
        });
        producer.IsBackground=true;
        double previous=-1;
        producer.Start();
        Volatile.Write(ref ready,1);
        int seen;
        do
        {
            Check(watchdog.ElapsedMilliseconds<10000,"thread stalled");
            seen=Volatile.Read(ref done);
            while(meter.TryTake(out var item))
            {
                Check(item.DetailTime>previous && Math.Abs(item.DetailTime*200-Math.Round(item.DetailTime*200))<1e-8, "SPSC publication");
                Check(item.DetailTime<.04 || Math.Abs(item.Low-.125)<1e-5,"partially written item");
                received++;previous=item.DetailTime;
            }
            Thread.Yield();
        }while(seen==0);
        Check(producer.Join(2500),"join timeout");
        Check(received>0 && received+meter.Dropped==count,"lost count");
        Console.WriteLine($"PASS concurrent FIFO {received} delivered, {meter.Dropped} dropped, {count} total");
    }

    static void GapAndBatch()
    {
        int renewed=0, shifted=0, controls=0, count=0;
        double maxStale=0, worst=0;
        foreach(int hz in new[]{8000,44100,44117,48000,88200,96000,192000})
        foreach(int channels in new[]{1,2,8})
        {
            int longBlock=hz/50, tiny=hz/200;
            var hot=new float[longBlock*channels]; Array.Fill(hot,1f);
            var zero=new float[tiny*channels];
            foreach(double quiet in new[]{.020,.030,.060,.099,.100,.101,1.0,5.0})
            {
                var m=new SplatBandMeter(hz);
                m.Process(hot,channels,5.0);
                while(m.TryTake(out _)){}
                m.Process(zero,channels,5.0+tiny/(double)hz+quiet);
                Check(m.TryTake(out var z,out double lag),"first block on resume lost");
                Check(lag>=0 && double.IsFinite(lag),"invalid time correction");
                if(z.Low+z.Mid+z.High!=0){renewed++;maxStale=Math.Max(maxStale,z.Low);}
                Check(!m.TryTake(out _),"extra gap window");
                ++count;
            }
            // Back-to-back callbacks may have equal wall times. Drain them as
            // one batch and compare the age to all the same data in one block.
            foreach(int blocks in new[]{2,3,8,15})
            foreach(double period in new[]{.0,.001,longBlock/(double)hz})
            {
                var split=new SplatBandMeter(hz);
                var joined=new SplatBandMeter(hz);
                var total=new float[hot.Length*blocks];hot.CopyTo(total,0);
                var blank=new float[hot.Length];
                for(int i=0;i<blocks;i++)
                    split.Process(i==0?hot:blank,channels,10.0-(blocks-1-i)*period);
                joined.Process(total,channels,10.0);
                int seen=0;
                while(joined.TryTake(out var a,out double x))
                {
                    Check(split.TryTake(out var b,out double y),"short batch");
                    Check(b.Low==a.Low && b.Mid==a.Mid && b.High==a.High,"batched energy");
                    Check(y>=0 && double.IsFinite(y) && x<=1e-10,"age range");
                    double error=Math.Max(Math.Abs(a.BassTime-x-(b.BassTime-y)),
                                          Math.Abs(a.DetailTime-x-(b.DetailTime-y)));
                    if(error>1e-10){shifted++;worst=Math.Max(worst,error);}
                    if(period==longBlock/(double)hz)controls++;
                    ++seen;
                }
                Check(seen==((blocks*longBlock+1)*200-1)/hz && !split.TryTake(out _),"batch count");
            }
        }
        Console.WriteLine($"Interrupted streams {count}, false peaks {renewed}, max RMS {maxStale:f6}. Wrong ages {shifted}, max error {worst*1000:f3} ms. Regular controls {controls}.");
        Check(renewed==0 && shifted==0 && controls>0,"stale windows or wrong age after mixer bursts");
    }

    static void Rescheduling()
    {
        int falseSplit=0, ghost=0, stale=0, steady=0;
        foreach(int hz in new[]{8000,44100,44117,48000,88200,96000,192000})
        foreach(int channels in new[]{1,2,8})
        {
            var a=new SplatBandMeter(hz);
            var b=new SplatBandMeter(hz);
            double ca=2, cb=2;
            int n=hz/50;
            var constant=new float[n*channels];Array.Fill(constant,.125f);
            for(int i=0;i<24;i++)
            {
                ca+=n/(double)hz;
                cb+=i==8 || i==12 || i==16 || i==20 ? 4.0*n/hz : i<8 ? n/(double)hz : 0;
                a.Process(constant,channels,ca);
                b.Process(constant,channels,cb);
                while(a.TryTake(out var p))
                {
                    if(!b.TryTake(out var q) || p.Low!=q.Low || p.Mid!=q.Mid || p.High!=q.High)falseSplit++;
                    steady++;
                }
                Check(!b.TryTake(out _),"duplicated window");
            }
            // Deliver actual silence immediately after the burst, with a second
            // gap. Past early callbacks must not conceal the interruption.
            var zero=new float[(hz/200)*channels];
            b.Process(zero,channels,cb+.060+(hz/200)/(double)hz);
            if(!b.TryTake(out var z) || z.Low+z.Mid+z.High!=0)ghost++;

            // A one second backlog with no wall-time progress. Even the newest
            // item in the full 64-place queue is now too old for display.
            var m=new SplatBandMeter(hz);
            for(int i=0;i<50;i++)m.Process(constant,channels,10.0);
            int queued=0;
            while(m.TryTake(out var p,out double lag))
            {
                if(10-p.DetailTime+lag<.65 || 10-p.BassTime+lag<.65)stale++;
                queued++;
            }
            Check(queued==64 && m.Dropped>120,"full queue");
        }
        Console.WriteLine($"Steady {steady}, changed samples {falseSplit}, revived after bursts {ghost}, stale queue {stale}.");
        Check(falseSplit+ghost+stale==0,"stale windows or wrong age after mixer bursts");
    }

    static void PrebufferedAudio()
    {
        int changed=0, controls=0, late=0, dropped=0;
        foreach(int hz in new[]{32000,44100,44117,48000,88200,96000})
        foreach(int batch in new[]{1,2,4,7,9})
        foreach(int frames in new[]{128,192,512,1024})
        {
            // Legitimate source energy can change from one window to the next.
            // Compare every band with independent, evenly spaced callbacks.
            if((batch-1)*frames>.24*hz)continue;
            var a=new SplatBandMeter(hz);
            var b=new SplatBandMeter(hz);
            double ca=2, cb=2;
            var v=new float[frames];
            for(int i=0;i<batch*5;i++)
            {
                if(i%batch==0)cb+=batch*frames/(double)hz;
                ca+=frames/(double)hz;
                for(int j=0;j<v.Length;j++)v[j]=.12f+.0002f*((j*13+i)%80);
                a.Process(v,1,ca);
                b.Process(v,1,cb);
                while(a.TryTake(out var p))
                {
                    if(!b.TryTake(out var q) || p.Low!=q.Low || p.Mid!=q.Mid || p.High!=q.High)changed++;
                    controls++;
                }
                while(b.TryTake(out _))changed++;
            }
            // A real long interruption must not be hidden by accumulated lead.
            b.Process(new float[hz/200],1,cb+1);
            if(!b.TryTake(out var z) || z.Low+z.Mid+z.High!=0)late++;
            dropped+=b.Dropped;
        }
        Console.WriteLine($"Buffered checks {controls}, mismatches {changed}, restored {late}, overflow {dropped}.");
        Check(changed+late+dropped==0,"stale windows or wrong age after mixer bursts");
    }

    static void Main()
    {
        GapAndBatch();
        Rescheduling();
        PrebufferedAudio();
        BlockIndependence();
        Degenerate();
        Interruptions();
        AlternatingBatches();
        Parallel();
        Costs();
        Console.WriteLine($"PASS {checks} assertions");
    }
}
