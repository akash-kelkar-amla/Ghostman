using System.Windows.Input;

namespace Ghostman.Mvvm;

public class RelayCommand : ICommand
{
    readonly Action? execute;
    readonly Action<object?>? executeWithParam;
    readonly Func<bool>? canExecute;
    readonly Func<object?, bool>? canExecuteWithParam;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        this.execute = execute;
        this.canExecute = canExecute;
    }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        this.executeWithParam = execute;
        this.canExecuteWithParam = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter)
    {
        if (canExecuteWithParam != null) return canExecuteWithParam(parameter);
        return canExecute?.Invoke() ?? true;
    }
    public void Execute(object? parameter)
    {
        if (executeWithParam != null) executeWithParam(parameter);
        else execute?.Invoke();
    }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Command that receives the bound CommandParameter (e.g. a menu item's target collection or a sort mode).</summary>
public class RelayCommand<T>(Action<T> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => parameter is T;
    public void Execute(object? parameter) { if (parameter is T t) execute(t); }
}

public class AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null) : ICommand
{
    bool running;
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !running && (canExecute?.Invoke() ?? true);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    public async void Execute(object? parameter)
    {
        running = true; CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await execute(); }
        finally { running = false; CanExecuteChanged?.Invoke(this, EventArgs.Empty); }
    }
}
