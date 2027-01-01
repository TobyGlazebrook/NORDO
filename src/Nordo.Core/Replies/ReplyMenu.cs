// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Radio;

namespace Nordo.Core.Replies;

/// <summary>What a button can do. The four directions suit a hat switch, but any buttons work.</summary>
public enum ReplyAction { MenuUhf, MenuVhf, Up, Right, Down, Left, Cancel }

/// <param name="Text">With its placeholders still in it.</param>
/// <param name="Picked">The numbers chosen from the menu.</param>
public sealed record ReplyRequest(string Text, bool Urgent, RadioName Radio, IReadOnlyDictionary<string, string> Picked);

/// <summary>What each direction does now. Null when it does nothing.</summary>
/// <param name="PilotChoosesRadio">It goes out on whichever radio they transmit on.</param>
public sealed record MenuView(RadioName Radio, string Title, string? Up, string? Right, string? Down, string? Left, string? RadioLabel = null, bool PilotChoosesRadio = false);

/// <summary>A state machine for the layered menu: layers, then phrases, then any numbers. Use it from one thread.</summary>
/// <param name="canSay">Phrases that can't be said leave a gap, so that every other phrase keeps its direction in every game.</param>
public sealed class ReplyMenu(Func<PhraseSet> phrases, Func<string, string?> value, Func<DateTime>? now = null, Func<Phrase, bool>? canSay = null)
{
    private static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(8);
    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private DateTime _lastPress;
    private RadioName _radio;
    private State? _state;

    public event Action<MenuView?>? Changed;
    public event Action<ReplyRequest>? Chosen;

    public bool IsOpen => _state is not null;

    /// <returns>False if the menu had no use for the button.</returns>
    public bool Press(ReplyAction action)
    {
        _lastPress = _now();
        switch (action)
        {
            case ReplyAction.MenuUhf or ReplyAction.MenuVhf:
                var radio = action == ReplyAction.MenuUhf ? RadioName.Uhf : RadioName.Vhf;
                if (_state is not null && _radio == radio) Show(null);
                else
                {
                    // Opening it for the other radio keeps your place.
                    _radio = radio;
                    Show(_state ?? LayerList());
                }
                return true;
            case ReplyAction.Cancel:
                if (_state is null) return false;
                Show(_state.Back);
                return true;
            default:
                if (_state is null) return false;
                if (_state.Choose(action) is { } act) act();
                return true;
        }
    }

    /// <summary>Call this about once a second, so a menu left alone closes by itself.</summary>
    public void Tick()
    {
        if (_state is not null && _now() - _lastPress >= CloseAfter) Show(null);
    }

    private void Show(State? state)
    {
        _state = state;
        Changed?.Invoke(state is null ? null : new MenuView(_radio, state.Title,
            state.Label(ReplyAction.Up), state.Label(ReplyAction.Right), state.Label(ReplyAction.Down), state.Label(ReplyAction.Left)));
    }

    private State LayerList()
    {
        State? self = null;
        return self = Page("Choose a layer", null, 0, phrases().Layers.Select(layer => (layer.Name, layer.Phrases.Any(CanSay) ? (Action?)(() => Show(PhraseList(layer, self!))) : null)).ToList());
    }

    private State PhraseList(Layer layer, State back) => Page(layer.Name, back, 0,
        layer.Phrases.Select(phrase => (Preview(phrase.Text), CanSay(phrase) ? (Action?)(() => Pick(phrase, new Dictionary<string, string>())) : null)).ToList());

    private bool CanSay(Phrase phrase) => canSay?.Invoke(phrase) != false;

    /// <summary>Four at a time. When there are more, the last direction turns the page.</summary>
    private State Page(string title, State? back, int from, IReadOnlyList<(string Label, Action? Choose)> items)
    {
        ReplyAction[] order = [ReplyAction.Up, ReplyAction.Right, ReplyAction.Down, ReplyAction.Left];
        var state = new State(title, back);
        var paged = items.Count > order.Length;
        foreach (var (item, direction) in items.Skip(from).Take(paged ? 3 : 4).Zip(order))
            if (item.Choose is { } choose) state.Add(direction, item.Label, choose);
        if (paged) state.Add(ReplyAction.Left, "More…", () => Show(Page(title, back, from + 3 < items.Count ? from + 3 : 0, items)));
        return state;
    }

    /// <summary>Asks for the next number the phrase needs, or sends it if there are none left.</summary>
    private void Pick(Phrase phrase, Dictionary<string, string> picked)
    {
        if (PhraseText.ToPick(phrase.Text).FirstOrDefault(name => !picked.ContainsKey(name)) is not { } next)
        {
            Show(null);
            Chosen?.Invoke(new ReplyRequest(phrase.Text, phrase.Urgent, _radio, picked));
            return;
        }
        Show(Number(phrase, picked, next, new int[PhraseText.Picked[next]], 0, _state));
    }

    private State Number(Phrase phrase, Dictionary<string, string> picked, string name, int[] digits, int at, State? back)
    {
        // A bearing can't start with more than 3.
        var highest = name == "bearing" && at == 0 ? 3 : 9;
        void Turn(int by)
        {
            var changed = digits.ToArray();
            changed[at] = (digits[at] + by + highest + 1) % (highest + 1);
            Show(Number(phrase, picked, name, changed, at, back));
        }

        var shown = string.Concat(digits.Select((d, i) => i == at ? $"[{d}]" : $" {d} "));
        var state = new State($"{char.ToUpperInvariant(name[0])}{name[1..]}{(name == "altitude" ? ", in thousands" : "")}: {shown}", back);
        state.Add(ReplyAction.Up, "Higher", () => Turn(1));
        state.Add(ReplyAction.Down, "Lower", () => Turn(-1));
        if (at > 0) state.Add(ReplyAction.Left, "Previous digit", () => Show(Number(phrase, picked, name, digits, at - 1, back)));
        var last = at == digits.Length - 1;
        state.Add(ReplyAction.Right, !last ? "Next digit" : PhraseText.ToPick(phrase.Text).Count(n => !picked.ContainsKey(n)) > 1 ? "Next number" : "Send", () =>
        {
            if (!last) Show(Number(phrase, picked, name, digits, at + 1, back));
            else Pick(phrase, new Dictionary<string, string>(picked) { [name] = string.Concat(digits) });
        });
        return state;
    }

    // Fills in what's already known, so the overlay shows what will be said.
    private string Preview(string text) => PhraseText.Fill(text, value).Shown;

    private sealed class State(string title, State? back)
    {
        private readonly Dictionary<ReplyAction, (string Label, Action Choose)> _choices = [];
        public string Title => title;
        public State? Back => back;
        public void Add(ReplyAction direction, string label, Action choose) => _choices[direction] = (label, choose);
        public string? Label(ReplyAction direction) => _choices.TryGetValue(direction, out var choice) ? choice.Label : null;
        public Action? Choose(ReplyAction direction) => _choices.TryGetValue(direction, out var choice) ? choice.Choose : null;
    }
}
