using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FiveDIIIRemote.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>An empty name tells the window to read every property again.</summary>
    protected void Changed([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }
}
