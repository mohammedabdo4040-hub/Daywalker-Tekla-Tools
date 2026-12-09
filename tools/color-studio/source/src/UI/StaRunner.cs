using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace OpenDcs.UI
{
    public sealed class StaRunner : IDisposable
    {
        private readonly Thread thread;
        private Dispatcher dispatcher;
        public StaRunner()
        {
            using (var ready = new ManualResetEventSlim())
            {
                thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "OpenDCS Tekla API" };
                thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.Wait();
            }
        }
        public Task<T> Run<T>(Func<T> work) => dispatcher.InvokeAsync(work, DispatcherPriority.Normal).Task;
        public void Dispose() { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
    }
}
