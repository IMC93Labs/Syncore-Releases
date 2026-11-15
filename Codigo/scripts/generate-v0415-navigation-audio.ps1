[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio\navigation.wav'))
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class GameSyncHubNavigationV0415
{
    const int Rate=48000;
    static double S(double cycles){return Math.Sin(2*Math.PI*cycles);}
    static double Sweep(double t,double from,double to,double length){return S(from*t+(to-from)*t*t/(2*length));}
    static double Env(double t,double length)
    {
        double attack=Math.Min(1,t/.006),release=Math.Min(1,(length-t)/.034);
        return Math.Max(0,Math.Min(attack,release))*Math.Exp(-15*t);
    }
    public static void Write(string path)
    {
        const double duration=.084;const int channels=2;
        int frames=(int)(duration*Rate),data=frames*channels*2;
        using(FileStream stream=new FileStream(path,FileMode.Create,FileAccess.Write))
        using(BinaryWriter writer=new BinaryWriter(stream))
        {
            writer.Write(new char[]{'R','I','F','F'});writer.Write(36+data);writer.Write(new char[]{'W','A','V','E'});
            writer.Write(new char[]{'f','m','t',' '});writer.Write(16);writer.Write((short)1);writer.Write((short)channels);writer.Write(Rate);
            writer.Write(Rate*channels*2);writer.Write((short)(channels*2));writer.Write((short)16);
            writer.Write(new char[]{'d','a','t','a'});writer.Write(data);
            for(int i=0;i<frames;i++)
            {
                double t=i/(double)Rate,e=Env(t,duration);
                for(int channel=0;channel<channels;channel++)
                {
                    double side=channel==0?.975:1.0;
                    double body=.078*Sweep(t,270,375,duration)+.041*Sweep(t,515,650,duration);
                    double air=.011*Sweep(t,920,1120,duration);
                    double value=Math.Tanh(side*e*(body+air)*.92);
                    writer.Write((short)(Math.Max(-.55,Math.Min(.55,value))*32767));
                }
            }
        }
    }
}
'@
[GameSyncHubNavigationV0415]::Write($output)
Get-FileHash $output -Algorithm SHA256
