// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Nordo.App.Views;

public sealed partial class LabelledSlider : UserControl
{
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<LabelledSlider, string>(nameof(Label), "");
    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<LabelledSlider, string>(nameof(Unit), "");
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<LabelledSlider, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> MinimumProperty = AvaloniaProperty.Register<LabelledSlider, double>(nameof(Minimum));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<LabelledSlider, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<LabelledSlider, double>(nameof(Step), 1);
    public static readonly DirectProperty<LabelledSlider, string> ShownProperty =
        AvaloniaProperty.RegisterDirect<LabelledSlider, string>(nameof(Shown), s => s.Shown);

    private string _shown = "";

    public LabelledSlider() => InitializeComponent();

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Unit { get => GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public string Shown { get => _shown; private set => SetAndRaise(ShownProperty, ref _shown, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == UnitProperty) Shown = $"{Value:F0} {Unit}".Trim();
    }
}
