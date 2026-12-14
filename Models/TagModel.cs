using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FlashNote.Models;

public class TagModel : INotifyPropertyChanged
{
    internal string? LibraryPath { get; set; }
    private string _name = string.Empty;
    private string _color = "#FF888888"; // Default Gray
    private bool _isPinned = false;

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string Color
    {
        get => _color;
        set { _color = value; OnPropertyChanged(); }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set { _isPinned = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => 
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
