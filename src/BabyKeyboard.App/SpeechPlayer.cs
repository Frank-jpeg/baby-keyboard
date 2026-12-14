using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace BabyKeyboard.App;

/// <summary>Queues short speech prompts on a dedicated background thread.</summary>
internal sealed class SpeechPlayer : IDisposable
{
    private readonly Channel<string> prompts = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = true
    });
    private readonly Thread thread;
    private volatile bool stopping;

    internal SpeechPlayer()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Learning speech" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal void Enqueue(string prompt)
    {
        if (!stopping && prompt.Length is > 0 and <= 32) prompts.Writer.TryWrite(prompt);
    }

    private void Run()
    {
        object? voice = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type is null) return;
            voice = Activator.CreateInstance(type);
            if (voice is null) return;
            SelectEnglishVoice(type, voice);
            while (!stopping)
            {
                if (!prompts.Reader.WaitToReadAsync().AsTask().Wait(100)) continue;
                while (prompts.Reader.TryRead(out string? prompt) && !stopping)
                    type.InvokeMember("Speak", System.Reflection.BindingFlags.InvokeMethod, null, voice, [prompt, 0]);
            }
        }
        catch (Exception ex) when (ex is COMException or System.Reflection.TargetInvocationException or
                                   InvalidOperationException or System.Security.SecurityException)
        {
            // Speech is optional; a missing voice or SAPI failure must not affect keyboard protection.
        }
        finally
        {
            if (voice is not null && Marshal.IsComObject(voice)) Marshal.FinalReleaseComObject(voice);
        }
    }

    private static void SelectEnglishVoice(Type voiceType, object voice)
    {
        object? tokens = null;
        object? token = null;
        try
        {
            tokens = voiceType.InvokeMember("GetVoices", System.Reflection.BindingFlags.InvokeMethod, null, voice, ["Language=409"]);
            if (tokens is null) return;
            int count = Convert.ToInt32(tokens.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, tokens, null));
            if (count == 0) return;
            token = tokens.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, tokens, [0]);
            if (token is not null) voiceType.InvokeMember("Voice", System.Reflection.BindingFlags.SetProperty, null, voice, [token]);
        }
        catch (Exception ex) when (ex is COMException or System.Reflection.TargetInvocationException or
                                   System.MissingMethodException or InvalidCastException or FormatException)
        {
            // Keep the system default voice when no English SAPI voice is installed.
        }
        finally
        {
            if (token is not null && Marshal.IsComObject(token)) Marshal.FinalReleaseComObject(token);
            if (tokens is not null && Marshal.IsComObject(tokens)) Marshal.FinalReleaseComObject(tokens);
        }
    }

    public void Dispose()
    {
        stopping = true;
        prompts.Writer.TryComplete();
        if (thread.IsAlive) thread.Join(300);
    }
}
