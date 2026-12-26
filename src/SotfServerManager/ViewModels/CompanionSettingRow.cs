using System.Globalization;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>An editable value of one companion. Only a value whose text the user changed is ever written to the save.</summary>
public sealed class CompanionCell : ObservableObject
{
    readonly int _typeId;
    readonly CompanionSetting _setting;
    string _original = "", _text = "";
    bool _enabled;

    public CompanionCell(int typeId, CompanionSetting setting)
    {
        _typeId = typeId;
        _setting = setting;
    }

    public string Text { get => _text; set => Set(ref _text, value); }
    public bool IsEnabled { get => _enabled; private set => Set(ref _enabled, value); }
    public string ToolTip => $"{CompanionService.NameOf(_typeId)}: {_setting.Tip} Allowed: {_setting.RangeText}.";
    public string AccessibleName => $"{CompanionService.NameOf(_typeId)}, {_setting.Group}, {_setting.Label}";

    /// <summary>Shows the value from the save; null = the companion cannot be edited (missing or dead).</summary>
    public void Load(double? value)
    {
        IsEnabled = value != null;
        _original = value is not { } v ? "" : double.IsNaN(v) ? "?" : v.ToString("0.#", CultureInfo.CurrentCulture);
        Text = _original;
    }

    public bool IsChanged => IsEnabled && Text.Trim() != _original;

    /// <summary>The edited value, or null if unchanged. Throws with an explanation if it is not a valid number.</summary>
    public CompanionChange? GetChange()
    {
        if (!IsChanged) return null;
        // Both "12.5" and "12,5" are accepted.
        if (!double.TryParse(Text.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || value < _setting.Min || value > _setting.Max)
            throw new InvalidOperationException($"{AccessibleName}: enter a number from {_setting.RangeText}.");
        return new CompanionChange(_typeId, _setting, value);
    }
}

/// <summary>One row in the companion settings table: a setting with a value for Kelvin and one for Virginia.</summary>
public sealed class CompanionSettingRow
{
    public CompanionSettingRow(CompanionSetting setting, bool firstInGroup)
    {
        Setting = setting;
        GroupHeader = firstInGroup ? setting.Group : null;
        Kelvin = new CompanionCell(Constants.KelvinTypeId, setting);
        Virginia = new CompanionCell(Constants.VirginiaTypeId, setting);
    }

    public CompanionSetting Setting { get; }
    public string? GroupHeader { get; }
    public string Label => $"{Setting.Label} ({Setting.RangeText})";
    public CompanionCell Kelvin { get; }
    public CompanionCell Virginia { get; }
    public IEnumerable<CompanionCell> Cells => [Kelvin, Virginia];
}
