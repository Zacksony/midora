using static Sample;
using Midora.AudioDevice;
using Midora.AudioDevice.BassWasapi.Internals;
using Midora.AudioDevice.BassWasapi.Settings;
using NativeBass = Midora.NativeInterops.Bass.BASS;
using NativeBassMidi = Midora.NativeInterops.BassMidi.BASSMIDI;
using NativeBassWasapi = Midora.NativeInterops.BassWasapi.BASSWASAPI;
static class Libraries
{
    static void Resolve(Assembly asm, string lib, string dll)
    {
        var h = NativeLibrary.Load(Path.Combine(Native, dll));
        NativeLibrary.SetDllImportResolver(asm, (a, _, _) => a.Equals(lib, StringComparison.OrdinalIgnoreCase) ? h : 0);
    }
    public static void Load(bool real)
    {
        Resolve(typeof(NativeBass).Assembly, NativeBass.LibraryName, "bass.dll");
        Resolve(typeof(NativeBassMidi).Assembly, NativeBassMidi.LibraryName, "bassmidi.dll");
        if (real)
        {
            InteractiveAudio.Require();
            Resolve(typeof(NativeBassWasapi).Assembly, NativeBassWasapi.LibraryName, "basswasapi.dll");
        }
    }
    public static string ObserveDefault()
    {
        InteractiveAudio.Require();
        var f = new BassWasapiOutputDeviceFactory(new BassWasapiAudioOutputDeviceSettings(Request));
        var d = f.GetDevices().Single(x => x.IsSystemDefault);
        var token = Digest(System.Text.Encoding.UTF8.GetBytes(d.Id));
        Log(new { test = "device", token, d.AudioFormat.SampleRate, d.AudioFormat.ChannelCount, d.AudioFormat.SampleFormat });
        return token;
    }
    public static BassWasapiOutputDevice Open(IAudioRenderSource source)
    {
        InteractiveAudio.Require();
        var f = new BassWasapiOutputDeviceFactory(new BassWasapiAudioOutputDeviceSettings(50));
        var d = f.GetDevices().Single(x => x.IsSystemDefault);
        if (d.AudioFormat.SampleRate != source.Format.SampleRate) throw new InvalidOperationException("rate");
        return (BassWasapiOutputDevice)f.Open(d, source);
    }
}
