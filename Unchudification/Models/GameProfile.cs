using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Unchudification.Models;

public sealed class GameProfile : INotifyPropertyChanged
{
    private bool _isEnabled = true;
    private int _pushUpTarget = 10;

    public string Name { get; set; } = string.Empty;
    public string ExecutableName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    /// <summary>Push-ups per death (1-200). Changes are announced so every view stays in step.</summary>
    public int PushUpTarget
    {
        get => _pushUpTarget;
        set
        {
            var clamped = Math.Clamp(value, 1, 200);
            if (_pushUpTarget == clamped)
            {
                return;
            }

            _pushUpTarget = clamped;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PushUpTarget)));
        }
    }

    public RecognitionProfile? Recognition { get; set; }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            _isEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
