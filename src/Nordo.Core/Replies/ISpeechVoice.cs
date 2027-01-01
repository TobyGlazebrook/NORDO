// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;

namespace Nordo.Core.Replies;

public interface ISpeechVoice
{
    /// <returns>48 kHz mono.</returns>
    short[] Render(string text);
}

/// <summary>Keeps finished speech, so a phrase starts as soon as its button is pressed.</summary>
public sealed class SpeechCache(ISpeechVoice voice)
{
    private const int MostKept = 500;
    private readonly ConcurrentDictionary<string, Lazy<short[]>> _ready = [];

    public short[] Get(string spoken)
    {
        if (_ready.Count >= MostKept) _ready.Clear();
        var rendered = _ready.GetOrAdd(spoken, text => new Lazy<short[]>(() => voice.Render(text)));
        try { return rendered.Value; }
        catch
        {
            _ready.TryRemove(spoken, out _); // So the next press tries again.
            throw;
        }
    }

    /// <summary>Gets phrases ready in the background. Ones with numbers still to pick are made when they're used.</summary>
    public void Prepare(PhraseSet phrases, Func<string, string?> value, CancellationToken ct)
    {
        foreach (var phrase in phrases.Layers.SelectMany(l => l.Phrases))
        {
            if (ct.IsCancellationRequested) return;
            var filled = PhraseText.Fill(phrase.Text, value);
            if (filled.Missing.Count == 0) Get(filled.Spoken);
        }
    }
}
