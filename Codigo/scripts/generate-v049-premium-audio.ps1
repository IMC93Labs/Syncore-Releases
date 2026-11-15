[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio'))
New-Item -ItemType Directory -Force -Path $output|Out-Null
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class GameSyncHubAudioV049
{
    const int Rate=48000;
    static double Clamp(double value){return Math.Max(-.92,Math.Min(.92,value));}
    static double Sine(double cycles){return Math.Sin(2*Math.PI*cycles);}
    static double Smooth(double t,double length,double attack,double release)
    {
        double a=Math.Min(1,t/attack),r=Math.Min(1,(length-t)/release);
        return Math.Max(0,Math.Min(a,r));
    }
    static void Write(string path,double seconds,Func<double,int,double> sample)
    {
        int channels=2,frames=(int)(seconds*Rate),data=frames*channels*2;
        using(FileStream stream=new FileStream(path,FileMode.Create,FileAccess.Write))
        using(BinaryWriter writer=new BinaryWriter(stream))
        {
            writer.Write(new char[]{'R','I','F','F'});writer.Write(36+data);writer.Write(new char[]{'W','A','V','E'});
            writer.Write(new char[]{'f','m','t',' '});writer.Write(16);writer.Write((short)1);writer.Write((short)channels);writer.Write(Rate);
            writer.Write(Rate*channels*2);writer.Write((short)(channels*2));writer.Write((short)16);
            writer.Write(new char[]{'d','a','t','a'});writer.Write(data);
            for(int i=0;i<frames;i++){double t=i/(double)Rate;for(int c=0;c<channels;c++)writer.Write((short)(Clamp(sample(t,c))*32767));}
        }
    }
    static double Chirp(double t,double f0,double f1,double length){return Sine(f0*t+(f1-f0)*t*t/(2*length));}
    static double Q(double hz,double loop){return Math.Round(hz*loop)/loop;}

    public static void Navigation(string path)
    {
        const double d=.072;
        Write(path,d,delegate(double t,int c){double e=Smooth(t,d,.004,.020)*Math.Exp(-26*t);double pan=c==0?.96:1.0;return pan*e*(.115*Chirp(t,1050,1370,d)+.040*Chirp(t,2180,2540,d)+.018*Sine(3370*t));});
    }
    public static void Accept(string path)
    {
        const double d=.176;
        Write(path,d,delegate(double t,int c){double e=Smooth(t,d,.008,.040)*Math.Exp(-7*t);double pan=c==0?.95:1.0;return pan*e*(.115*Chirp(t,430,780,d)+.075*Chirp(t,690,1120,d)+.025*Chirp(t,1450,1780,d));});
    }
    public static void Back(string path)
    {
        const double d=.154;
        Write(path,d,delegate(double t,int c){double e=Smooth(t,d,.006,.035)*Math.Exp(-9*t);double pan=c==0?1.0:.94;return pan*e*(.125*Chirp(t,760,390,d)+.060*Chirp(t,1120,690,d)+.020*Sine((1840-320*t/d)*t));});
    }
    public static void Error(string path)
    {
        const double d=.216;
        Write(path,d,delegate(double t,int c){double pulse=.5+.5*Math.Cos(2*Math.PI*8*t);double e=Smooth(t,d,.006,.040)*Math.Exp(-7*t);return e*pulse*(.105*Chirp(t,360,285,d)+.045*Chirp(t,620,510,d))*(c==0?1.0:.96);});
    }
    public static void Notification(string path)
    {
        const double d=.294;
        Write(path,d,delegate(double t,int c){double e=Smooth(t,d,.010,.060)*Math.Exp(-5*t);double lift=.65+.35*Math.Sin(Math.PI*t/d);return e*lift*(.085*Chirp(t,540,690,d)+.055*Chirp(t,810,1040,d)+.018*Sine(1660*t))*(c==0?.96:1.0);});
    }
    public static void Ambient(string path)
    {
        const double loop=150.0;
        double[] tones={Q(196.00,loop),Q(246.94,loop),Q(293.66,loop),Q(369.99,loop),Q(493.88,loop)};
        Write(path,loop,delegate(double t,int c)
        {
            double side=c==0?1.0:-1.0;
            double breathe=.72+.18*Sine(t/30.0)+.10*Sine(t/50.0);
            double pad=.030*Sine(tones[0]*t+side*.015*Sine(t/25.0))+.024*Sine(tones[1]*t+side*.012)+.018*Sine(tones[2]*t-side*.010)+.011*Sine(tones[3]*t);
            double phase=t%7.5,window=Math.Pow(Math.Sin(Math.PI*phase/7.5),8);
            int particle=((int)(t/7.5))%5;double particleHz=tones[particle]+tones[4];
            double particles=window*(.026*Sine(particleHz*t+side*.08)+.012*Sine((particleHz*1.503)*t-side*.05));
            double texture=.006*Sine(Q(1180,loop)*t+.8*Sine(t/15.0))+.004*Sine(Q(1730,loop)*t+side*.4*Sine(t/10.0));
            return breathe*pad+particles+texture;
        });
    }
}
'@
[GameSyncHubAudioV049]::Navigation((Join-Path $output 'navigation.wav'))
[GameSyncHubAudioV049]::Accept((Join-Path $output 'accept.wav'))
[GameSyncHubAudioV049]::Back((Join-Path $output 'back.wav'))
[GameSyncHubAudioV049]::Error((Join-Path $output 'error.wav'))
[GameSyncHubAudioV049]::Notification((Join-Path $output 'notification.wav'))
[GameSyncHubAudioV049]::Ambient((Join-Path $output 'ambient-loop.wav'))
Get-FileHash (Join-Path $output '*.wav') -Algorithm SHA256
