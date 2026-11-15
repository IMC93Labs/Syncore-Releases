[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio'))
New-Item -ItemType Directory -Force -Path $output|Out-Null
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class GameSyncHubAudioV0410
{
    const int Rate=48000;
    static double Sine(double cycles){return Math.Sin(2*Math.PI*cycles);}
    static double Clamp(double value){return Math.Max(-.90,Math.Min(.90,value));}
    static double Envelope(double t,double length,double attack,double release)
    {
        double a=Math.Min(1,t/attack),r=Math.Min(1,(length-t)/release);
        return Math.Max(0,Math.Min(a,r));
    }
    static double Sweep(double t,double from,double to,double length){return Sine(from*t+(to-from)*t*t/(2*length));}
    static double Quantized(double hz,double loop){return Math.Round(hz*loop)/loop;}
    static void Write(string path,double seconds,Func<double,int,double> sample)
    {
        const int channels=2;int frames=(int)(seconds*Rate),data=frames*channels*2;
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
    public static void Navigation(string path)
    {
        const double d=.086;
        Write(path,d,delegate(double t,int c){
            double e=Envelope(t,d,.004,.025)*Math.Exp(-20*t),side=c==0?.97:1.0;
            double body=.100*Sweep(t,300,410,d)+.078*Sweep(t,540,710,d);
            double glass=.038*Sweep(t,1080,1420,d)+.012*Sine(2200*t);
            return side*e*(body+glass);
        });
    }
    public static void Accept(string path)
    {
        const double d=.205;
        Write(path,d,delegate(double t,int c){
            double e=Envelope(t,d,.007,.052)*Math.Exp(-5.5*t),side=c==0?.95:1.0;
            double body=.135*Sweep(t,285,510,d)+.090*Sweep(t,470,820,d);
            double shine=.040*Sweep(t,900,1460,d)+.016*Sweep(t,1700,2200,d);
            return side*e*(body+shine);
        });
    }
    public static void Back(string path)
    {
        const double d=.178;
        Write(path,d,delegate(double t,int c){
            double e=Envelope(t,d,.006,.045)*Math.Exp(-6.8*t),side=c==0?1.0:.95;
            double body=.130*Sweep(t,610,285,d)+.073*Sweep(t,940,490,d);
            double air=.026*Sweep(t,1540,930,d);
            return side*e*(body+air);
        });
    }
    public static void Ambient(string path)
    {
        const double loop=150.0;
        double[] tones={Quantized(98.00,loop),Quantized(146.83,loop),Quantized(196.00,loop),Quantized(246.94,loop),Quantized(329.63,loop)};
        Write(path,loop,delegate(double t,int c){
            double side=c==0?1.0:-1.0;
            double breathe=.72+.14*Sine(t/30.0)+.08*Sine(t/50.0);
            double bed=.026*Sine(tones[0]*t+side*.035*Sine(t/50.0))+
                       .024*Sine(tones[1]*t-side*.025*Sine(t/30.0))+
                       .019*Sine(tones[2]*t+side*.018)+.012*Sine(tones[3]*t-side*.012);
            double pulse=.5-.5*Math.Cos(2*Math.PI*t/10.0);
            double light=pulse*pulse*(.018*Sine(tones[4]*t+side*.10)+.009*Sine((tones[4]*1.5)*t-side*.06));
            double shimmer=.004*Sine(Quantized(784,loop)*t+.35*Sine(t/25.0))+
                           .003*Sine(Quantized(1176,loop)*t+side*.25*Sine(t/15.0));
            return breathe*bed+light+shimmer;
        });
    }
}
'@
[GameSyncHubAudioV0410]::Navigation((Join-Path $output 'navigation.wav'))
[GameSyncHubAudioV0410]::Accept((Join-Path $output 'accept.wav'))
[GameSyncHubAudioV0410]::Back((Join-Path $output 'back.wav'))
[GameSyncHubAudioV0410]::Ambient((Join-Path $output 'ambient-loop.wav'))
Get-FileHash (Join-Path $output '*.wav') -Algorithm SHA256
