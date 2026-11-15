using LibreHardwareMonitor.Hardware;
using SynCore.ControllerVirtualization.Shared;
using System.Text.Json;
namespace SynCore.ControllerBroker;
// Fixed CPU-only query. No client-supplied module, path, MSR or hardware control.
internal static class CpuTemperatureSession
{
    internal static void Serve(BinaryReader reader,BinaryWriter writer,object outputGate)
    {
        Computer? computer=null;CpuTemperatureReading? previous=null;
        try
        {
            using var installed=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if(installed is not null){computer=new Computer{IsCpuEnabled=true};computer.Open();}
            while(reader.ReadByte()==1)
            {
                CpuTemperatureReading result;
                if(previous is not null&&DateTimeOffset.UtcNow-previous.Timestamp<TimeSpan.FromSeconds(1)){lock(outputGate){writer.Write((byte)14);writer.Write(JsonSerializer.Serialize(previous));writer.Flush();}continue;}
                try
                {
                    var values=new List<CpuTemperatureReading>();
                    if(computer is not null)foreach(var hardware in computer.Hardware.Where(h=>h.HardwareType==HardwareType.Cpu))
                    {
                        hardware.Update();foreach(var sensor in hardware.Sensors.Where(s=>s.SensorType==SensorType.Temperature&&CpuTemperatureReading.IsPackage(s.Name)))
                        {var sample=new CpuTemperatureReading(DateTimeOffset.UtcNow,sensor.Value,sensor.Name,sensor.Identifier.ToString());if(sample.FreshValue(DateTimeOffset.UtcNow) is not null)values.Add(sample);}
                    }
                    result=values.OrderByDescending(x=>x.Celsius).FirstOrDefault()??new(DateTimeOffset.UtcNow,null,Error:computer is null?"CPU provider not configured":"CPU Package unavailable");
                }
                catch(Exception ex)when(ex is not OutOfMemoryException){result=new(DateTimeOffset.UtcNow,null,Error:"CPU Package unavailable");}
                previous=result;lock(outputGate){writer.Write((byte)14);writer.Write(JsonSerializer.Serialize(result));writer.Flush();}
            }
        }
        finally{computer?.Close();}
    }
}
