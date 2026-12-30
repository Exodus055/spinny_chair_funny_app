using System.Diagnostics;
using System.IO;

namespace SpinCounter;

public static class Checks
{
    public static async Task Run(TextWriter log)
    {
        int failed=0;
        void Check(string name,bool ok)
        {
            log.WriteLine($"{(ok?"OK":"FAIL")}  {name}");
            if(!ok) failed++;
        }
        int frames=0;
        await Camera.Stream("", bytes=>{ if(bytes.Length==Vision.Bytes && bytes.Max()>25) frames++; },CancellationToken.None,true);
        Check("FFmpeg test source",frames==15);
        var devices = Camera.ParseDevices("\"USB Camera\" (video)\n\"Virtual Cam\" (none)\nAlternative name \"@device_sw_{860BB310-5D01-11D0-BD3B-00A0C911CE86}\"\n\"Mic\" (audio)\n\"Unknown\" (none)");
        Check("video devices only",devices.SequenceEqual(["USB Camera","Virtual Cam"]));
        log.WriteLine("Sources: " + string.Join(", ", await Camera.Devices()));
        var profile=Demo.Train();
        var data=new byte[Vision.Bytes];
        int n=0;
        Counter Sim(int length,Func<int,double> laps,Func<int,bool>? skip=null,bool noise=false)
        {
            var ctr=new Counter(profile);
            for(int i=0;i<=length;i++)
            {
                if(skip?.Invoke(i)==true) continue;
                Demo.Draw(data,laps(i)*Math.Tau,noise?4:0,noise?-3:0,noise?(int)(20*Math.Cos(i*.1)):0,noise?(int)(6*Math.Sin(i*.13)):0);
                if(noise)
                    for(int y=100;y<145;y++)
                        for(int x=170;x<190;x++) data[(y*640+x)*3+i%3]=252;
                ctr.Feed(i/15d,Vision.Describe(data,Area.Default));
                n++;
            }
            return ctr;
        }
        foreach(int period in new[]{18,27,42,63,109})
        foreach(int direction in new[]{1,-1})
        {
            var ctr=Sim(4*period,i=>direction*i/(double)period);
            Check($"{direction*900d/period:F1} rpm: {ctr.Turns} turns, measured {ctr.LastRpm:F1}",ctr.Turns==4 && Math.Abs(ctr.LastRpm*period/900-1)<.12);
        }
        Check("stationary with brightness shifts",Sim(150,i=>0,null,true).Turns==0);
        Check("partial reversal",Sim(180,i=>.25-.25*Math.Cos(i*Math.Tau/60)).Turns==0);
        Check("below threshold then reversed",Sim(240,i=>.40-.40*Math.Cos(i*Math.Tau/120)).Turns==0);
        foreach (int dir in new[]{1,-1})
        {
            var gate = new Counter(profile);
            int tick=0;
            void At(double phase)
            {
                var match=Enumerable.Range(0,profile.Views.Length).MinBy(j=>Math.Abs(profile.Phase[j]-(dir==1?phase:1-phase)));
                gate.Feed(tick++/15d,profile.Views[phase==0?0:match]);
            }
            for(int i=0;i<88;i++) At(i/100d);
            Check($"no early count {dir}",gate.Turns==0);
            for(int i=88;i<=93;i++) At(i/100d);
            Check($"round up {dir}",gate.Turns==1 && gate.WaitingForCenter);
            for(int i=0;i<90;i++) At(i%2==0?.91:.88);
            for(int i=88;i>8;i--) At(i/100d);
            tick+=15;
            Demo.Draw(data,0,26);
            for(int i=0;i<10;i++) gate.Feed(tick++/15d,Vision.Describe(data,Area.Default));
            Check($"still blocked after jitter, reversal, timeout and lateral shift {dir}",gate.Turns==1 && gate.WaitingForCenter);
            Demo.Draw(data,0,0,26);
            for(int i=0;i<10;i++) gate.Feed(tick++/15d,Vision.Describe(data,Area.Default));
            Check($"still blocked after vertical shift {dir}",gate.Turns==1 && gate.WaitingForCenter);
            At(0);
            Check($"centered again {dir}",!gate.WaitingForCenter);
            for(int i=0;i<=93;i++) At(i/100d);
            Check($"next lap {dir}",gate.Turns==2);
        }
        Check("one full turn each way",Sim(120,i=>1-Math.Abs(60-i)/60d).Turns==2);
        Check("no count after blackout",Sim(60,i=>i/60d,i=>i>10 && i<28).Turns==0);
        Check("recovery after blackout",Sim(180,i=>i/60d,i=>i>10 && i<28).Turns==2);
        Check("missed frames",Sim(180,i=>i/45d,i=>i%13==9).Turns==4);
        Check("speed changes",Sim(180,i=>i/60d+.08*Math.Sin(Math.Tau*i/60)).Turns==3);
        var noisy=Sim(245,i=>Math.Min(4,i/60d),null,true);
        Check($"translated, leaning, changing light, colored distraction: {noisy.Turns}",noisy.Turns==4);
        foreach (int shift in new[]{-13,13})
        {
            var moved = new Counter(profile);
            for(int i=-10;i<=185;i++)
            {
                Demo.Draw(data, Math.Clamp(i/60d,0,3)*Math.Tau,shift,-5,14,4);
                moved.Feed((i+10)/15d,Vision.Describe(data,Area.Default));
            }
            Check($"translated {shift}px: {moved.Turns}",moved.Turns==3);
        }
        foreach (var test in new[]{"static","double","half","backtrack"})
        {
            var list=new List<float[]>();
            for(int i=-10;i<110;i++)
            {
                double x=Math.Clamp(i/90d,0,1);
                Demo.Draw(data,Math.Tau*(test switch {"static"=>0,"double"=>2*x,"half"=>.5*x,_=>Math.Min(x,1-x)}));
                list.Add(Vision.Describe(data,Area.Default));
            }
            bool rejected=false;
            try { Profile.Learn(list); } catch(ArgumentException) { rejected=true; }
            Check("reject "+test,rejected);
        }
        var training=new List<float[]>();
        for(int i=-7;i<=135;i++)
        {
            double x=Math.Clamp((i-6)/80d,0,1);
            Demo.Draw(data,-Math.Tau*(x+.08*Math.Sin(Math.Tau*x)),0,0,(int)(8*Math.Sin(i*.28)),(int)(4*Math.Cos(i*.14)));
            training.Add(Vision.Describe(data,Area.Default));
        }
        var reversed=new Counter(Profile.Learn(training));
        for(int i=-10;i<135;i++)
        {
            Demo.Draw(data,Math.Clamp(i/42d,0,3)*Math.Tau,2,-1,-10);
            reversed.Feed((i+10)/15d,Vision.Describe(data,Area.Default));
        }
        Check($"nonuniform training in opposite direction: {reversed.Turns}",reversed.Turns==3);
        var sw=Stopwatch.StartNew();
        var counter=new Counter(profile);
        for(int i=0;i<2000;i++) counter.Feed(i/15d,Vision.Describe(data,Area.Default));
        log.WriteLine($"{n} frames; processing only {sw.Elapsed.TotalMilliseconds/2000:F3} ms/frame");
        if(failed!=0) throw new Exception($"{failed} failed");
    }
}
