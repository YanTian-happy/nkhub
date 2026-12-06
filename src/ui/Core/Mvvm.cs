using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace NkHubNative;

/// <summary>
/// 极简 MVVM 基类（纯 System.ComponentModel，不引任何第三方库）。
/// Set 用 CallingMemberName 自动发 PropertyChanged，属性写法：
///     string _x = "";
///     public string X { get => _x; set => Set(ref _x, value); }
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

/// <summary>同步命令；可传 CanExecute 用来禁用按钮。</summary>
public sealed class RelayCommand : ICommand
{
    readonly Action _run;
    readonly Func<bool>? _can;

    public RelayCommand(Action run, Func<bool>? can = null)
    {
        _run = run;
        _can = can;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _can?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) _run();
    }

    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// 异步命令：执行期间 CanExecute=false，避免重复点。
/// 异常一律吞掉并交给 onError（页面里通常写 Toast / Diag）。
/// </summary>
public sealed class AsyncRelayCommand : ICommand
{
    readonly Func<Task> _run;
    readonly Action<Exception>? _onError;
    bool _busy;

    public AsyncRelayCommand(Func<Task> run, Action<Exception>? onError = null)
    {
        _run = run;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_busy;

    public async void Execute(object? parameter)
    {
        if (_busy) return;
        _busy = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _run(); }
        catch (Exception ex) { _onError?.Invoke(ex); }
        finally
        {
            _busy = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
