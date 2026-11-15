# Original SYNCORE interface cues. Deterministic stereo PCM, 48 kHz / 16-bit.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
$audioDirectory=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\assets\Console\Audio'))
Add-Type -TypeDefinition @'
using System;
using System.IO;
public static class SynCoreUiAudio {
    public static void Write(string path,double duration,double[] frequencies,double[] starts) {
        const int rate=48000;int count=(int)(duration*rate);
        using(var writer=new BinaryWriter(File.Create(path))) {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+count*4);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);
            writer.Write((short)1);writer.Write((short)2);writer.Write(rate);writer.Write(rate*4);
            writer.Write((short)4);writer.Write((short)16);writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));writer.Write(count*4);
            for(int i=0;i<count;i++) {
                double t=i/(double)rate,left=0,right=0;
                for(int n=0;n<frequencies.Length;n++) {
                    double age=t-starts[n];if(age<0)continue;
                    double remaining=duration-t;
                    double envelope=Math.Min(1,age/.006)*Math.Min(1,remaining/.035)*Math.Exp(-age*15);
                    double phase=2*Math.PI*frequencies[n]*age;
                    left+=(Math.Sin(phase)+.13*Math.Sin(phase*2))*envelope;
                    right+=(Math.Sin(phase)+.13*Math.Sin(phase*2+.12))*envelope;
                }
                writer.Write((short)(Math.Tanh(left*.18)*32767));writer.Write((short)(Math.Tanh(right*.18)*32767));
            }
        }
    }
}
'@
[SynCoreUiAudio]::Write((Join-Path $audioDirectory 'navigation.wav'),.095,@(587.33),@(0))
[SynCoreUiAudio]::Write((Join-Path $audioDirectory 'accept.wav'),.27,@(587.33,880,1174.66),@(0,.055,.11))
[SynCoreUiAudio]::Write((Join-Path $audioDirectory 'back.wav'),.20,@(440,293.66),@(0,.05))
[SynCoreUiAudio]::Write((Join-Path $audioDirectory 'notification.wav'),.36,@(587.33,739.99,880),@(0,.07,.14))
[SynCoreUiAudio]::Write((Join-Path $audioDirectory 'error.wav'),.26,@(329.63,311.13),@(0,.09))
