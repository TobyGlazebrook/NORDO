// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Platform;
using Avalonia.Threading;
using Nordo.App.ViewModels;

namespace Nordo.App;

/// <summary>
/// Shows what's on the overlay as a web page, for programs such as OpenKneeboard that can put a page inside a VR
/// headset. Only this PC can open it. Other websites can't read it, because it never gives them permission and it
/// answers to no name but localhost.
/// </summary>
public sealed class CaptionPage(OverlayViewModel overlay, Action<string> log) : IDisposable
{
    public const int Port = 47810;
    public static readonly string Address = $"http://localhost:{Port}/";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private HttpListener? _listener;

    /// <returns>What went wrong, or null.</returns>
    public string? Show(bool wanted)
    {
        if (wanted == _listener is not null) return null;
        if (!wanted)
        {
            _listener?.Close();
            _listener = null;
            return null;
        }
        var listener = new HttpListener { Prefixes = { Address } };
        try { listener.Start(); }
        catch (HttpListenerException e)
        {
            log($"The caption page couldn't start: {e.Message}");
            return $"The page couldn't start, because another program may be using its address. {e.Message}";
        }
        _listener = listener;
        _ = Task.Run(() => ServeAsync(listener));
        return null;
    }

    public void Dispose() => Show(false);

    private async Task ServeAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            try
            {
                var context = await listener.GetContextAsync();
                var (type, body) = context.Request.Url?.AbsolutePath switch
                {
                    "/" => ("text/html; charset=utf-8", await PageAsync()),
                    "/now" => ("application/json", JsonSerializer.SerializeToUtf8Bytes(await Dispatcher.UIThread.InvokeAsync(Now), Json)),
                    _ => ("", null),
                };
                using var response = context.Response;
                response.Headers["Cache-Control"] = "no-store";
                if (body is null)
                {
                    response.StatusCode = 404;
                    continue;
                }
                response.ContentType = type;
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException) { } // It closed, or the reader went away.
        }
    }

    private static async Task<byte[]> PageAsync()
    {
        using var copy = new MemoryStream();
        await using var page = AssetLoader.Open(new Uri("avares://NordoBMS/Assets/captions.html"));
        await page.CopyToAsync(copy);
        return copy.ToArray();
    }

    private object Now() => new
    {
        overlay.Notice,
        overlay.IsRecording,
        overlay.ShowRadios,
        Lines = overlay.Lines.Select(l => new { l.Caption.Radio, l.Caption.RadioLabel, l.Caption.State, Speaker = l.Caption.Speaker?.Name, l.SpeakerColour, l.Caption.SteppedOn, l.Caption.Words }).ToList(),
        Replies = overlay.Replies.Select(r => new { r.Lead, r.Said, r.Unsaid, r.Trail }).ToList(),
        overlay.MenuTitle,
        overlay.Menu,
    };
}
