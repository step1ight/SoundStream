using System;

namespace SoundStream
{
    internal static class Levels
    {
        static void Verify(bool pass,string name)
        {
            if(!pass)throw new InvalidOperationException(name);
            Console.WriteLine("OK  "+name);
        }
        static void Tone(float[] samples,double level)
        {
            for(int i=0;i<samples.Length/2;i++) samples[2*i]=samples[2*i+1]=(float)(level*Math.Sin(2*Math.PI*i/48));
        }
        static double Rms(float[] samples)
        {
            double e=0;
            foreach(float f in samples)e+=(double)f*f;
            return Math.Sqrt(e/samples.Length);
        }
        static double Run(MusicLevel control,float[] block,double peak,int blocks,bool on)
        {
            for(int i=0;i<blocks;i++) {Tone(block,peak);control.Process(block,block.Length/2,on);}
            return Rms(block);
        }

        public static void Check()
        {
            Verify(Screen.InitialSend(150,true)==100 && Screen.InitialSend(35,true)==100
                && Screen.InitialSend(60,false)==60,"Upgrade avoids stacking legacy boost on app or files");
            Verify(Screen.InitialSend(0,true)==0 && Screen.InitialSend(0,false)==0 &&
                Screen.InitialSend(20,true)==20 && Screen.InitialSend(35,false)==35,"Preserve mute and low manual levels");
            var control=new MusicLevel(48000);
            var samples=new float[960];
            double pre=Run(control,samples,.0070710678118655,100,false);
            double post=Run(control,samples,.0070710678118655,150,true);
            Verify(Math.Abs(pre-.005)<1e-6 && Math.Abs(post-.15849)<.001,
                String.Format("Quiet source {0:F1} to {1:F1} dBFS RMS, manual fader at unity",20*Math.Log10(pre),20*Math.Log10(post)));
            double loud=Run(control,samples,.95,1,true);
            Verify(Math.Abs(loud-.95/Math.Sqrt(2))<.0001 && control.Gain==1,"No inherited overboost on sudden loud signal");
            double floor=Run(control,samples,.00005,150,true);
            Verify(floor<.00004 && control.Gain==1,"Ignore near-silent background");
            double capped=Run(control,samples,.0008,270,true);
            Verify(capped>.035 && capped<=.0363 && control.Gain<=64,"Bound automatic gain");
            Verify(Run(control,samples,0,80,true)==0 && control.Gain==1,"No self-noise, reset after pause");
            Run(control,samples,.007,100,true);
            double off=Run(control,samples,.007,60,false);
            Verify(Math.Abs(off-.007/Math.Sqrt(2))<1e-6 && control.Gain==1,"Disable auto without residual gain");

            using(var owner=new Engine(null)) {
                owner.MusicGain=1;owner.FileGain=.5f;owner.AutoMusic=true;
                var m=new Engine.Mixer(owner,48000,480,48000,0);
                owner.ReadPad=(outp,n)=>{for(int j=0;j<n*2;j++)outp[j]=.12f;return n;};
                var output=new float[960];
                for(int n=0;n<200;n++) {
                    Tone(samples,.006);m.Music.PushStereo(samples,480);m.Read(output,480,2);
                }
                Verify(owner.LevelGain>20 && Rms(output)>.14 && Rms(output)<.2,"Automatic gain in actual mixer");
                owner.MusicGain=0;
                for(int n=0;n<5;n++) {Tone(samples,.006);m.Music.PushStereo(samples,480);m.Read(output,480,2);}
                Verify(Math.Abs(Rms(output)-.06)<1e-5,"Mute music while leaving the file fader unchanged");
                owner.MusicGain=4;
                for(int n=0;n<10;n++) {
                    Tone(samples,.98);m.Music.PushStereo(samples,480);m.Read(output,480,2);
                    foreach(float f in output) if(!(Math.Abs(f)<=.9601)) throw new Exception("Mixer overload");
                }
                Verify(true,"Manual boost plus track switch stays under limiter ceiling");
            }
            Verify(ChatAudio.IsDiscord("discord") && ChatAudio.IsDiscord("DiscordPTB") && !ChatAudio.IsDiscord("DiscordUpdater"),
                "Recognize active desktop Discord processes by exact name");
        }
    }
}
