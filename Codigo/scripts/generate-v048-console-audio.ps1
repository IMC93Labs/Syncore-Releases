[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$output=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Assets\Console\Audio'))
New-Item -ItemType Directory -Force -Path $output|Out-Null
Add-Type -TypeDefinition @'
using System;
using System.IO;

public static class ConsoleAudioV048
{
    const int Rate=44100;
    static double Clamp(double value){return Math.Max(-1.0,Math.Min(1.0,value));}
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
    static double Tone(double hz,double t){return Math.Sin(2*Math.PI*hz*t);}
    static double Pulse(double t,double period,double decay){double p=t%period;return Math.Exp(-decay*p);}

    public static void Ambient(string path)
    {
        double[] bass={55.00,61.74,46.25,51.91,55.00,69.30};
        double[] notes={220.00,277.18,329.63,369.99,440.00,493.88,554.37,659.25};
        Write(path,48.0,delegate(double t,int channel)
        {
            int section=((int)(t/8.0))%bass.Length;double b=bass[section];
            double bed=.026*Tone(b,t)+.016*Tone(b*2.002,t)+.010*Tone(b*3.01,t);
            double step=Math.Floor(t*2.0);double note=notes[((int)step+section*2)%notes.Length];
            double pluck=Pulse(t,.5,9.0)*(.070*Tone(note,t)+.026*Tone(note*2.003,t));
            double glassPhase=t%4.0;double glass=Math.Exp(-2.4*glassPhase)*(.035*Tone(notes[(section+4)%notes.Length]*2,t)+.018*Tone(notes[(section+1)%notes.Length]*3.01,t));
            double motion=.012*Tone(880.0+25*Math.Sin(t*.31),t)+.008*Tone(1320.0+37*Math.Sin(t*.23),t);
            double pan=channel==0?1.0+.22*Math.Sin(t*.17):1.0-.22*Math.Sin(t*.17);
            double fade=Math.Min(1.0,Math.Min(t/1.8,(48.0-t)/1.8));
            return fade*(bed+pan*(pluck+glass)+motion)*.78;
        });
    }
    public static void Focus(string path)
    {
        Write(path,.055,delegate(double t,int channel){double e=Math.Exp(-52*t);double hz=1180-260*t/.055;return e*(.16*Tone(hz,t)+.055*Tone(hz*2.01,t))*(channel==0?.96:1.0);});
    }
    public static void Accept(string path)
    {
        Write(path,.16,delegate(double t,int channel){double e=Math.Sin(Math.PI*Math.Min(1,t/.018))*Math.Exp(-15*t);return e*(.14*Tone(620+620*t,t)+.08*Tone(930+420*t,t))*(channel==0?.94:1.0);});
    }
    public static void Back(string path)
    {
        Write(path,.19,delegate(double t,int channel){double e=Math.Sin(Math.PI*Math.Min(1,t/.015))*Math.Exp(-13*t);return e*(.15*Tone(720-360*t/.19,t)+.075*Tone(480-150*t/.19,t))*(channel==0?1.0:.92);});
    }
}
'@
[ConsoleAudioV048]::Ambient((Join-Path $output 'ambient-nova.wav'))
[ConsoleAudioV048]::Focus((Join-Path $output 'focus.wav'))
[ConsoleAudioV048]::Accept((Join-Path $output 'accept.wav'))
[ConsoleAudioV048]::Back((Join-Path $output 'back.wav'))
Get-FileHash (Join-Path $output 'ambient-nova.wav'),(Join-Path $output 'focus.wav'),(Join-Path $output 'accept.wav'),(Join-Path $output 'back.wav') -Algorithm SHA256
