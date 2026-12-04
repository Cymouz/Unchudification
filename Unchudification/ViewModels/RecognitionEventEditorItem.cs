using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Unchudification.ViewModels;

public sealed class RecognitionEventEditorItem : INotifyPropertyChanged
{
    public RecognitionEventEditorItem(Models.RecognitionEventProfile model)
    {
        Model = model;
    }

    public Models.RecognitionEventProfile Model { get; }
    public string Name => Model.Name;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshName()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
    }
}
