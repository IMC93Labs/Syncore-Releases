[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio'))
New-Item -ItemType Directory -Force -Path $output|Out-Null
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class GameSyncHubAudioV0412
{
    const int Rate=48000;
    static double S(double cycles){return Math.Sin(2*Math.PI*cycles);}
    static double Sweep(double t,double from,double to,double length){return S(from*t+(to-from)*t*t/(2*length));}
    static double Env(double t,double length,double attack,double release)
    {
        return Math.Max(0,Math.Min(Math.Min(1,t/attack),Math.Min(1,(length-t)/release)));
    }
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
            for(int i=0;i<frames;i++){double t=i/(double)Rate;for(int c=0;c<channels;c++){double value=Math.Tanh(sample(t,c)*1.08)/1.08;writer.Write((short)(Math.Max(-.88,Math.Min(.88,value))*32767));}}
        }
    }
    public static void Move(string path)
    {
        const double d=.078;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.003,.024)*Math.Exp(-22*t),side=c==0?.965:1.0;
            double soft=.118*Sweep(t,285,405,d)+.064*Sweep(t,575,735,d);
            double air=.026*Sweep(t,1180,1480,d)+.008*S(2320*t);
            return side*e*(soft+air);
        });
    }
    public static void Accept(string path)
    {
        const double d=.226;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.006,.062)*Math.Exp(-4.8*t),side=c==0?.945:1.0;
            double first=.128*Sweep(t,315,520,d)+.068*Sweep(t,610,880,d);
            double second=.050*Sweep(t,980,1510,d)+.017*Sweep(t,1680,2260,d);
            double arrival=.032*S(740*t)*Math.Pow(Math.Sin(Math.PI*Math.Min(1,t/.10)),2);
            return side*e*(first+second+arrival);
        });
    }
    public static void Back(string path)
    {
        const double d=.204;
        Write(path,d,delegate(double t,int c){
            double e=Env(t,d,.005,.058)*Math.Exp(-5.8*t),side=c==0?1.0:.945;
            double retreat=.138*Sweep(t,720,300,d)+.074*Sweep(t,1080,520,d);
            double tail=.027*Sweep(t,1580,820,d)-.018*Sweep(t,410,245,d);
            return side*e*(retreat+tail);
        });
    }
}
'@
[GameSyncHubAudioV0412]::Move((Join-Path $output 'navigation.wav'))
[GameSyncHubAudioV0412]::Accept((Join-Path $output 'accept.wav'))
[GameSyncHubAudioV0412]::Back((Join-Path $output 'back.wav'))
Get-FileHash (Join-Path $output 'navigation.wav'),(Join-Path $output 'accept.wav'),(Join-Path $output 'back.wav') -Algorithm SHA256
