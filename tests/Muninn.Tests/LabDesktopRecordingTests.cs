using System.Diagnostics;
using Muninn.Media;
using Muninn.Recording;
using Xunit;

namespace Muninn.Tests;

public sealed class LabDesktopRecordingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Packed_synthetic_pixels_encode_only_planned_outputs(int mode)
    {
        var settings = new AppSettings { AllowedRecordingDisplays=["a","b"] };
        MonitorInfo a = new("a","a",-320,0,320,180) { CaptureIdentity="a" };
        MonitorInfo b = new("b","b",0,0,640,360) { CaptureIdentity="b" };
        var plan = DisplayLayout.Create(1,settings,[a,b],["a","b"],(DisplayLayoutMode)mode,LabDesktopRecording.Limits)!;
        var input = new LabDesktopRecording.Input(plan);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var paths=plan.Outputs.Select((_,i)=>Path.Combine(directory.FullName,$"{i}.mkv.part")).ToArray();
            using var process=Process.Start(input.Encoder(paths))!;
            var error=process.StandardError.ReadToEndAsync();
            var pixels=new byte[input.Bytes];
            for (int i=0;i<input.Sources.Length;i++)
            {
                var monitor=input.Sources[i];
                for (int y=0;y<monitor.Height;y++)
                    for(int x=0;x<monitor.Width;x++)
                        pixels[input.Offset(i)+y*input.Stride+x*4+(monitor==a?2:0)]=255;
            }
            for(int frame=0;frame<12;frame++) await process.StandardInput.BaseStream.WriteAsync(pixels);
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(process.ExitCode==0,await error);
            for(int i=0;i<paths.Length;i++)
            {
                var info=await MediaInfo.ProbeAsync(paths[i],localOnly:true);
                Assert.Equal(plan.Outputs[i].Width,info.Video!.Width);
                Assert.Equal(plan.Outputs[i].Height,info.Video.Height);
                Assert.InRange(info.Duration,0.38,0.42);
                var decode=new ProcessStartInfo(Deps.FFmpeg!) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true };
                foreach (string arg in new[]{"-v","error","-i",paths[i],"-frames:v","1","-pix_fmt","rgb24","-f","rawvideo","pipe:1"})
                    decode.ArgumentList.Add(arg);
                using var reader=Process.Start(decode)!;
                var frame=new byte[info.Video.Width*info.Video.Height*3];
                await reader.StandardOutput.BaseStream.ReadExactlyAsync(frame);
                await reader.WaitForExitAsync();
                Assert.Equal(0,reader.ExitCode);
                foreach (var tile in plan.Outputs[i].Tiles)
                {
                    int center=((tile.Y+tile.Height/2)*info.Video.Width+tile.X+tile.Width/2)*3;
                    Assert.True(frame[center+(tile.Source==a?0:2)]>220);
                    Assert.True(frame[center+(tile.Source==a?2:0)]<30);
                }
            }
        }
        finally { directory.Delete(true); }
    }
}
