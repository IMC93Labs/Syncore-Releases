[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio'))
New-Item -ItemType Directory -Force -Path $output|Out-Null
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class GameSyncHubAudioV0411
{
    const int Rate=48000;
    static double S(double cycles){return Math.Sin(2*Math.PI*cycles);}
    static double Limit(double value){return Math.Tanh(value*1.12)/1.12;}
    static double Env(double t,double length,double attack,double release)
    {
        double a=Math.Min(1,t/attack),r=Math.Min(1,(length-t)/release);
        return Math.Max(0,Math.Min(a,r));
    }
    static double Sweep(double t,double from,double to,double length){return S(from*t+(to-from)*t*t/(2*length));}
    static double Q(double hz,double loop){return Math.Round(hz*loop)/loop;}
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
            for(int i=0;i<frames;i++){double t=i/(double)Rate;for(int c=0;c<channels;c++)writer.Write((short)(Math.Max(-.90,Math.Min(.90,Limit(sample(t,c))))*32767));}
        }
    }
    public static void Move(string path)
    {
        const double d=.092;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.0035,.030)*Math.Exp(-18*t),side=c==0?.96:1.0;
            double body=.122*Sweep(t,255,365,d)+.076*Sweep(t,510,690,d);
            double detail=.035*Sweep(t,1040,1330,d)+.010*S(2050*t);
            return side*e*(body+detail);
        });
    }
    public static void Accept(string path)
    {
        const double d=.218;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.006,.058)*Math.Exp(-5.0*t),side=c==0?.94:1.0;
            double body=.145*Sweep(t,270,525,d)+.095*Sweep(t,455,885,d);
            double light=.043*Sweep(t,870,1510,d)+.015*Sweep(t,1560,2240,d);
            return side*e*(body+light);
        });
    }
    public static void Back(string path)
    {
        const double d=.192;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.005,.052)*Math.Exp(-6.3*t),side=c==0?1.0:.94;
            double body=.142*Sweep(t,650,270,d)+.082*Sweep(t,990,470,d);
            double tail=.030*Sweep(t,1500,760,d)-.012*S(315*t);
            return side*e*(body+tail);
        });
    }
    public static void Ambient(string path)
    {
        const double loop=150.0;
        double[] tone={Q(82.41,loop),Q(123.47,loop),Q(164.81,loop),Q(207.65,loop),Q(277.18,loop)};
        Write(path,loop,delegate(double t,int c){
            double side=c==0?1.0:-1.0;
            double motion=.75+.11*S(t/30.0)+.07*S(t/50.0);
            double bed=.025*S(tone[0]*t+side*.030*S(t/50.0))+
                       .024*S(tone[1]*t-side*.022*S(t/30.0))+
                       .020*S(tone[2]*t+side*.017)+.012*S(tone[3]*t-side*.011);
            double scan=.5-.5*Math.Cos(2*Math.PI*t/12.5);scan*=scan;
            double particles=scan*(.017*S(tone[4]*t+side*.085)+.008*S((tone[4]*2)*t-side*.045));
            double air=.0035*S(Q(988.88,loop)*t+.30*S(t/25.0))+
                       .0025*S(Q(1483.32,loop)*t+side*.20*S(t/15.0));
            return motion*bed+particles+air;
        });
    }
}
'@
[GameSyncHubAudioV0411]::Move((Join-Path $output 'navigation.wav'))
[GameSyncHubAudioV0411]::Accept((Join-Path $output 'accept.wav'))
[GameSyncHubAudioV0411]::Back((Join-Path $output 'back.wav'))
[GameSyncHubAudioV0411]::Ambient((Join-Path $output 'ambient-loop.wav'))
Get-FileHash (Join-Path $output '*.wav') -Algorithm SHA256
