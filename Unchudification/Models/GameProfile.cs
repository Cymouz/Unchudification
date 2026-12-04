using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Unchudification.Models;

public sealed class GameProfile : INotifyPropertyChanged
{
    private bool _isEnabled = true;

    public string Name { get; set; } = string.Empty;
    public string ExecutableName { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public int PushUpTarget { get; set; } = 10;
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
