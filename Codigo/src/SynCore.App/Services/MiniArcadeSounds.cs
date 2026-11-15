using NAudio.Wave;

namespace SynCore.App.Services;

// Optional synthesized cues. Device initialization and release never run on the launch dispatcher.
internal sealed class MiniArcadeSounds : IDisposable
{
    private Task work=Task.CompletedTask;
    private WaveOutEvent? output;
    private BufferedWaveProvider? buffer;
    private volatile bool disposed;
    private long lastCue;
    internal void Play(bool gameOver)
    {
        if(disposed||Environment.TickCount64-lastCue<90)return;lastCue=Environment.TickCount64;
        work=work.ContinueWith(_=>
        {
            if(disposed)return;
            try
            {
                if(output is null){buffer=new(new WaveFormat(22050,16,1)){DiscardOnBufferOverflow=true};output=new(){DesiredLatency=60};output.Init(buffer);if(disposed){Release();return;}output.Play();}
                var samples=new byte[2205*2];var frequency=gameOver?185:660;
                for(var i=0;i<2205;i++){var value=(short)(Math.Sin(i*frequency*2*Math.PI/22050)*Math.Sin(Math.PI*i/2205)*3600);samples[i*2]=(byte)(value&255);samples[i*2+1]=(byte)(value>>8);}
                buffer!.ClearBuffer();buffer.AddSamples(samples,0,samples.Length);
            }
            catch{Release();}
        },TaskScheduler.Default);
    }
    public void Dispose(){disposed=true;work=work.ContinueWith(_=>Release(),TaskScheduler.Default);}
    private void Release(){try{output?.Stop();output?.Dispose();}catch{}output=null;buffer=null;}
}
