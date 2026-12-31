using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Input;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>
/// The 5 MVVM behavioral contracts of ADR 0045, checked on Ghostman's own view models (the toolkit tests itself):
/// 1. RelayCommand&lt;T&gt;.CanExecute returns false (and does not throw) on null or mismatched parameter types for both reference and value types.
/// 2. AsyncRelayCommand prevents concurrent execution (AllowConcurrentExecutions = false) and raises CanExecuteChanged at start and end.
/// 3. Exceptions from async commands reach the UI synchronization context (not silently swallowed).
/// 4. Send/Cancel command cancellation semantics with CancellationToken.
/// 5. PropertyChanged fires strictly when values change (EqualityComparer default), preserving tab dirty state dots and autosave dependencies.
/// </summary>
public class MvvmEquivalenceTests
{
    // =========================================================================================
    // Behavior 1: RelayCommand<T>.CanExecute null and type safety
    // =========================================================================================

    [Fact]
    public void Behavior1_TabsViewModel_SelectCommand_guards_null_and_wrong_types()
    {
        var vm = new TabsViewModel((_, _) => Task.CompletedTask);
        var initialTab = vm.Selected;
        ICommand selectCommand = vm.SelectCommand;

        Assert.True(selectCommand.CanExecute(initialTab));
        Assert.False(selectCommand.CanExecute(null));
        Assert.False(selectCommand.CanExecute("not a tab"));
        Assert.False(selectCommand.CanExecute(12345));

        // Execute with invalid arguments must not throw or alter state
        selectCommand.Execute(null);
        Assert.Same(initialTab, vm.Selected);

        selectCommand.Execute("invalid");
        Assert.Same(initialTab, vm.Selected);
    }

    [Fact]
    public void Behavior1_CollectionsViewModel_SortCommand_guards_null_and_wrong_types()
    {
        var collections = new ObservableCollection<Collection>
        {
            new() { Name = "Beta", Requests = { new() { Name = "Z" }, new() { Name = "A" } } }
        };
        var vm = new CollectionsViewModel(collections);
        ICommand sortCommand = vm.SortCommand;

        // Valid enum value
        Assert.True(sortCommand.CanExecute(RequestSort.NameAscending));

        // Null and mismatched types must return false
        Assert.False(sortCommand.CanExecute(null));
        Assert.False(sortCommand.CanExecute("NameAscending"));
        Assert.False(sortCommand.CanExecute(999));
        Assert.False(sortCommand.CanExecute(new object()));

        // Execute with invalid values must not throw
        sortCommand.Execute(null);
        sortCommand.Execute("wrong");
    }

    [Fact]
    public void Behavior1_CookiesViewModel_DeleteCommand_guards_null_and_wrong_types()
    {
        var jar = new System.Net.CookieContainer();
        var vm = new CookiesViewModel(jar);
        var row = new CookieRow(new System.Net.Cookie("session", "123", "/", "test.local"));
        ICommand deleteCommand = vm.DeleteCommand;

        Assert.True(deleteCommand.CanExecute(row));
        Assert.False(deleteCommand.CanExecute(null));
        Assert.False(deleteCommand.CanExecute("invalid"));
        Assert.False(deleteCommand.CanExecute(42));

        // Execute with invalid values must not throw
        deleteCommand.Execute(null);
        deleteCommand.Execute("invalid");
    }

    // =========================================================================================
    // Behavior 2: AsyncRelayCommand concurrency guarding and CanExecuteChanged
    // =========================================================================================

    [Fact]
    public async Task Behavior2_RequestTabViewModel_SendCommand_disabled_while_in_flight()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var tab = new RequestTabViewModel(async (_, _) =>
        {
            sendStarted.TrySetResult(true);
            await tcs.Task;
        }, _ => Task.CompletedTask);

        var canExecuteFired = 0;
        tab.SendCommand.CanExecuteChanged += (_, _) =>
        {
            canExecuteFired++;
            if (canExecuteFired >= 2 && tab.SendCommand.CanExecute(null))
            {
                sendFinished.TrySetResult(true);
            }
        };

        Assert.True(tab.SendCommand.CanExecute(null));
        Assert.False(tab.IsSending);
        Assert.Equal(0, canExecuteFired);

        tab.SendCommand.Execute(null);
        await sendStarted.Task;

        Assert.False(tab.SendCommand.CanExecute(null));
        Assert.True(tab.IsSending);
        Assert.True(canExecuteFired >= 1);

        tcs.SetResult(true);
        await sendFinished.Task;

        Assert.True(tab.SendCommand.CanExecute(null));
        Assert.False(tab.IsSending);
        Assert.True(canExecuteFired >= 2);
    }

    // =========================================================================================
    // Behavior 3: Exceptions from async commands reach the UI (not silently swallowed)
    // =========================================================================================

    [Fact]
    public async Task Behavior3_RequestTabViewModel_SendCommand_fault_resets_IsSending_and_surfaces_exception()
    {
        using var syncContext = new CapturingSynchronizationContext();

        var tab = new RequestTabViewModel(async (_, _) =>
        {
            await Task.Yield();
            throw new HttpRequestException("Network failure during send");
        }, _ => Task.CompletedTask);

        tab.SendCommand.Execute(null);

        var timeout = Task.Delay(3000);
        var completed = await Task.WhenAny(syncContext.ExceptionTask, timeout);
        Assert.True(completed == syncContext.ExceptionTask, "Send exception was not dispatched to the SynchronizationContext.");

        var ex = await syncContext.ExceptionTask;
        Assert.IsType<HttpRequestException>(ex);
        Assert.Equal("Network failure during send", ex.Message);

        // Tab state must reset cleanly
        Assert.False(tab.IsSending);
        Assert.True(tab.SendCommand.CanExecute(null));
    }

    // =========================================================================================
    // Behavior 4: Send/Cancel command cancellation semantics
    // =========================================================================================

    [Fact]
    public async Task Behavior4_CancelCommand_cancels_in_flight_send_token()
    {
        var sendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken capturedToken = default;

        var tab = new RequestTabViewModel(async (_, ct) =>
        {
            capturedToken = ct;
            sendStarted.TrySetResult(true);

            // Not disposed here: Cancel runs Task.Delay's callback first, and when the await resumes inline on that
            // stack, leaving this scope would drop the registration before its turn (the Ubuntu flake). The command
            // disposes the token source once the send has finished.
            ct.Register(() => cancellationObserved.TrySetResult(true));
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                // Handled cancellation
            }
            finally
            {
                sendFinished.TrySetResult(true);
            }
        }, _ => Task.CompletedTask);

        Assert.False(tab.IsSending);
        Assert.True(tab.SendCommand.CanExecute(null));

        tab.SendCommand.Execute(null);
        await sendStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(tab.IsSending);
        Assert.False(tab.SendCommand.CanExecute(null));
        Assert.False(capturedToken.IsCancellationRequested);

        // Cancel the in-flight send
        tab.CancelCommand.Execute(null);

        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(capturedToken.IsCancellationRequested);

        await sendFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Wait for tab.IsSending to be cleared in the command finally block
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while ((tab.IsSending || !tab.SendCommand.CanExecute(null)) && DateTime.UtcNow < timeout)
        {
            await Task.Delay(10);
        }

        // State restored after cancellation
        Assert.False(tab.IsSending);
        Assert.True(tab.SendCommand.CanExecute(null));
    }

    [Fact]
    public void Behavior4_CancelCommand_when_not_sending_does_nothing_and_does_not_throw()
    {
        var tab = new RequestTabViewModel((_, _) => Task.CompletedTask, _ => Task.CompletedTask);

        Assert.False(tab.IsSending);

        // Executing cancel when idle must be safe
        tab.CancelCommand.Execute(null);

        Assert.False(tab.IsSending);
    }

    [Fact]
    public async Task Behavior4_Supports_subsequent_send_after_cancelled_send()
    {
        var sendCount = 0;
        var firstCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var tab = new RequestTabViewModel(async (_, ct) =>
        {
            sendCount++;
            if (sendCount == 1)
            {
                using var reg = ct.Register(() => firstCancelled.TrySetResult(true));
                try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
            }
            else
            {
                secondFinished.TrySetResult(true);
            }
        }, _ => Task.CompletedTask);

        // First send -> cancel
        tab.SendCommand.Execute(null);
        tab.CancelCommand.Execute(null);
        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var timeout = DateTime.UtcNow.AddSeconds(10);
        while ((tab.IsSending || !tab.SendCommand.CanExecute(null)) && DateTime.UtcNow < timeout)
        {
            await Task.Delay(10);
        }

        Assert.False(tab.IsSending);
        Assert.True(tab.SendCommand.CanExecute(null));

        // Second send -> complete normally
        tab.SendCommand.Execute(null);
        await secondFinished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        timeout = DateTime.UtcNow.AddSeconds(10);
        while ((tab.IsSending || !tab.SendCommand.CanExecute(null)) && DateTime.UtcNow < timeout)
        {
            await Task.Delay(10);
        }

        Assert.Equal(2, sendCount);
        Assert.False(tab.IsSending);
    }

    // =========================================================================================
    // Behavior 5: PropertyChanged fires only on change (EqualityComparer default), dirty dots & autosave
    // =========================================================================================

    [Fact]
    public void Behavior5_RequestTabViewModel_dirty_tracking_tab_dots_depend_on_change_equality()
    {
        var tab = new RequestTabViewModel((_, _) => Task.CompletedTask, _ => Task.CompletedTask);

        Assert.False(tab.IsDirty);

        // Modify editor property -> dirty tab dot appears (IsDirty = true)
        tab.Editor.Url = "https://test.local/changed";
        Assert.True(tab.IsDirty);

        // Reverting back to baseline restores IsDirty = false
        tab.Editor.Url = "";
        Assert.False(tab.IsDirty);
    }

    [Fact]
    public void Behavior5_TabsViewModel_Selected_fires_only_when_selection_changes()
    {
        var vm = new TabsViewModel((_, _) => Task.CompletedTask);
        vm.NewCommand.Execute(null);

        var first = vm.Items[0];
        var second = vm.Items[1];
        vm.SelectCommand.Execute(first);

        var selectedChanges = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabsViewModel.Selected)) selectedChanges++;
        };

        // Selecting same tab must not fire PropertyChanged
        vm.Selected = first;
        Assert.Equal(0, selectedChanges);

        // Selecting different tab fires PropertyChanged once
        vm.Selected = second;
        Assert.Equal(1, selectedChanges);

        // Selecting second tab again must not fire
        vm.Selected = second;
        Assert.Equal(1, selectedChanges);
    }

    [Fact]
    public void Behavior5_EnvironmentsViewModel_Selected_fires_only_when_environment_changes()
    {
        var env1 = new EnvironmentSet { Id = "env-1", Name = "Dev" };
        var env2 = new EnvironmentSet { Id = "env-2", Name = "Prod" };
        var vm = new EnvironmentsViewModel([env1, env2], null);

        var selectedChanges = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EnvironmentsViewModel.Selected)) selectedChanges++;
        };

        vm.Selected = env1;
        Assert.Equal(1, selectedChanges);

        // Assigning the same environment must not fire PropertyChanged
        vm.Selected = env1;
        Assert.Equal(1, selectedChanges);

        vm.Selected = env2;
        Assert.Equal(2, selectedChanges);
    }

    // =========================================================================================
    // Test Synchronization Context Helper
    // =========================================================================================

    sealed class CapturingSynchronizationContext : SynchronizationContext, IDisposable
    {
        readonly SynchronizationContext? previous;
        readonly TaskCompletionSource<Exception> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CapturingSynchronizationContext()
        {
            previous = Current;
            SetSynchronizationContext(this);
        }

        public Task<Exception> ExceptionTask => tcs.Task;
        public ConcurrentQueue<Exception> CapturedExceptions { get; } = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                CapturedExceptions.Enqueue(ex);
                tcs.TrySetResult(ex);
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            try
            {
                d(state);
            }
            catch (Exception ex)
            {
                CapturedExceptions.Enqueue(ex);
                tcs.TrySetResult(ex);
            }
        }

        public override SynchronizationContext CreateCopy() => this;

        public void Dispose()
        {
            SetSynchronizationContext(previous);
        }
    }
}
