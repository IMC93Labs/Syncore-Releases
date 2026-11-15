[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$codigo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$target=Join-Path $codigo 'Assets\Console\Audio\ambient-nova.wav'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;

public static class GameSyncHubNovaAudio
{
    private static double Clamp(double value,double minimum,double maximum){return Math.Max(minimum,Math.Min(maximum,value));}
    public static void Generate(string target)
    {
        const int rate=44100,seconds=36,channels=2,bits=16;
        int frames=rate*seconds,dataBytes=frames*channels*(bits/8);
        double[][] chords={
            new[]{146.83,220.00,277.18,329.63},
            new[]{123.47,185.00,246.94,329.63},
            new[]{164.81,246.94,329.63,415.30},
            new[]{110.00,220.00,277.18,369.99}
        };
        double[] sparkle={659.25,739.99,830.61,987.77,1108.73,987.77};
        using(var stream=File.Create(target))
        using(var writer=new BinaryWriter(stream,Encoding.ASCII,false))
        {
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+dataBytes);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);writer.Write((short)1);writer.Write((short)channels);writer.Write(rate);writer.Write(rate*channels*2);writer.Write((short)(channels*2));writer.Write((short)bits);
        writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(dataBytes);
        for(int i=0;i<frames;i++)
        {
            double t=i/(double)rate,segment=t/9.0;int chord=(int)segment%4,next=(chord+1)%4;double phase=segment-Math.Floor(segment);
            double blend=Clamp((phase-.80)/.20,0,1);blend=blend*blend*(3-2*blend);
            double pad=0;
            for(int note=0;note<4;note++)
            {
                double a=chords[chord][note],b=chords[next][note];
                double va=Math.Sin(2*Math.PI*a*t)+.22*Math.Sin(2*Math.PI*a*2*t+.3*note);
                double vb=Math.Sin(2*Math.PI*b*t)+.22*Math.Sin(2*Math.PI*b*2*t+.3*note);
                pad+=(va*(1-blend)+vb*blend)*(note==0?.075:.052);
            }
            double bass=.07*Math.Sin(2*Math.PI*(chords[chord][0]/2)*t);
            double shimmerPhase=(t%6)/6.0,shimmerEnv=Math.Pow(Math.Sin(Math.PI*shimmerPhase),6);
            double shimmer=.035*shimmerEnv*Math.Sin(2*Math.PI*sparkle[((int)(t/6))%sparkle.Length]*t);
            double breath=.78+.12*Math.Sin(2*Math.PI*t/12)+.08*Math.Sin(2*Math.PI*t/5.5);
            double edge=Math.Min(1,Math.Min(t/1.5,(seconds-t)/1.5));
            double sample=(pad+bass+shimmer)*breath*Math.Max(0,edge);
            double pan=.18*Math.Sin(2*Math.PI*t/18),left=sample*(1-pan),right=sample*(1+pan);
            writer.Write((short)Math.Round(Clamp(left,-.92,.92)*32767));
            writer.Write((short)Math.Round(Clamp(right,-.92,.92)*32767));
        }
        }
    }
}
'@
[GameSyncHubNovaAudio]::Generate($target)
$hash=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
Write-Output "CREATED=$target"
Write-Output "SHA256=$hash"
