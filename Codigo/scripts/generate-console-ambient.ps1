# Original SYNCORE console soundscape: evolving tonal pad, no noise layer.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$target=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\assets\Console\Audio\ambient-loop.wav'))
Add-Type -TypeDefinition @"
using System;
using System.IO;
public static class SynCoreAmbientBed {
    public static void Write(string path) {
        const int rate=48000,seconds=32,count=rate*seconds;
        double[] tones={110,164.8125,220,261.625,329.625,440,523.25,659.25};
        double[] gains={.055,.045,.065,.045,.04,.022,.018,.012};
        using(var writer=new BinaryWriter(File.Create(path))) {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+count*4);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);
            writer.Write((short)1);writer.Write((short)2);writer.Write(rate);writer.Write(rate*4);
            writer.Write((short)4);writer.Write((short)16);writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));writer.Write(count*4);
            // Integral cycles and periodic envelopes keep the loop continuous.
            for(int i=0;i<count;i++) {
                double t=i/(double)rate,cycle=2*Math.PI*t/seconds,left=0,right=0;
                for(int j=0;j<tones.Length;j++) {
                    double envelope=.72+.28*Math.Cos(cycle+(j%3)*2*Math.PI/3);
                    double phase=2*Math.PI*tones[j]*t+j*.6;
                    left+=gains[j]*envelope*Math.Sin(phase+.06*Math.Sin(cycle));
                    right+=gains[j]*envelope*Math.Sin(phase+.18+.06*Math.Sin(cycle+.5));
                }
                // A restrained high harmonic shimmer instead of fan-like air.
                double shimmer=.008*Math.Pow(.5+.5*Math.Cos(4*cycle),4);
                left+=shimmer*Math.Sin(2*Math.PI*880*t);right+=shimmer*Math.Sin(2*Math.PI*880*t+.3);
                writer.Write((short)(left*32767));writer.Write((short)(right*32767));
            }
        }
    }
}
"@
[SynCoreAmbientBed]::Write($target)