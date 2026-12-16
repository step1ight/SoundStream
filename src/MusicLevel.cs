using System;

namespace SoundStream
{
    // One instance per captured programme stream. The detector sees the same
    // mono sum that goes to the microphone, before any fader, pads or voice.
    internal sealed class MusicLevel
    {
        const double Target=0.158489319; // -16 dBFS RMS
        const double Ceiling=64;         // +36.1 dB
        readonly int rate;
        double power, peakHold, gain=1;
        int quiet;
        bool tracking;
        public float Gain { get {return (float)gain;} }
        public MusicLevel(int rate) { this.rate=rate; }
        static float Clean(float x) { return x>=-8f && x<=8f ? x : 0f; }

        public void Process(float[] stereo,int n,bool enabled)
        {
            if(n<=0) return;
            if(!enabled && gain==1 && !tracking) return;
            double sum=0, peak=0;
            for(int i=0;i<2*n;i+=2) {
                float a=Clean(stereo[i]), b=Clean(stereo[i+1]);
                stereo[i]=a; stereo[i+1]=b;
                double x=(a+b)*.5;
                sum+=x*x;
                peak=Math.Max(peak,Math.Max(Math.Abs(a),Math.Abs(b)));
            }
            double seconds=(double)n/rate, block=sum/n;
            double desired=1;
            if(!enabled) {
                tracking=false; quiet=0; peakHold=power=0;
            } else if(block<1e-8 || peak<0.0002) {
                // Don't keep raising the gain in gaps. A prolonged pause or
                // muted player resets the detector before the next track.
                quiet=Math.Min(rate,quiet+n);
                if(quiet>=rate/2) { tracking=false; gain=1; peakHold=power=0; }
                return;
            } else {
                quiet=0;
                if(!tracking) { power=block; tracking=true; }
                else {
                    double tau=block>power ? .045 : .90;
                    power+=(block-power)*(1-Math.Exp(-seconds/tau));
                }
                peakHold=Math.Max(peak,peakHold*Math.Exp(-seconds/.70));
                desired=Math.Max(1,Math.Min(Ceiling,Math.Min(Target/Math.Sqrt(power),.87/peakHold)));
            }
            // Only boost quiet sources. A change to a loud track immediately
            // lowers the safe ceiling for this block, then the mix limiter
            // handles the user's additional manual gain.
            double safe=peak>0 ? Math.Max(1,.92/peak) : Ceiling;
            double from=Math.Min(gain,safe);
            double time=enabled ? (desired>from ? .14 : .035) : .014;
            double to=Math.Min(safe,from+(desired-from)*(1-Math.Exp(-seconds/time)));
            if(!enabled && to<1.002) to=1;
            double step=(to-from)/n;
            for(int i=0;i<2*n;i+=2) {
                from+=step;
                stereo[i]*=(float)from; stereo[i+1]*=(float)from;
            }
            gain=to;
        }
    }
}
