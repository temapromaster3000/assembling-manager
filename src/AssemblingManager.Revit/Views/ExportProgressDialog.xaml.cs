using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace AssemblingManager.Revit.Views
{
    /// <summary>
    /// Немодальное окно прогресса. Позволяет отменить экспорт между листами,
    /// пока команда крутит цикл на главном потоке Revit.
    /// </summary>
    public partial class ExportProgressDialog : Window
    {
        private bool _cancelRequested;
        private bool _finished;

        public ExportProgressDialog(int totalCount)
        {
            InitializeComponent();

            ProgressBar.Maximum = Math.Max(1, totalCount);
            StatusTextBlock.Text = totalCount > 0
                ? $"Подготовка к экспорту {totalCount} листов…"
                : "Подготовка к экспорту…";
        }

        public bool IsCancellationRequested
        {
            get { return _cancelRequested; }
        }

        public void SetProgress(int done, int total, string label)
        {
            ProgressBar.Maximum = Math.Max(1, total);
            ProgressBar.Value = Math.Min(Math.Max(0, done), total);

            if (done >= total)
            {
                StatusTextBlock.Text = "Завершаю…";
                return;
            }

            StatusTextBlock.Text = string.IsNullOrEmpty(label)
                ? $"Экспорт {done + 1} из {total}…"
                : $"Экспорт {done + 1} из {total}: {label}";
        }

        /// <summary>Дать WPF перерисовать окно и обработать нажатие «Отмена».</summary>
        public void Pump()
        {
            DispatcherFrame frame = new DispatcherFrame();

            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));

            Dispatcher.PushFrame(frame);
        }

        public void Finish()
        {
            _finished = true;

            try
            {
                if (IsVisible)
                {
                    Close();
                }
            }
            catch
            {
                // Окно могло ещё не успеть показаться — закрывать нечего.
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_finished)
            {
                _cancelRequested = true;
                ButtonCancel.IsEnabled = false;
                StatusTextBlock.Text = "Останавливаю после текущего листа…";
                e.Cancel = true;
            }

            base.OnClosing(e);
        }

        private void ButtonCancel_Click(object sender, RoutedEventArgs e)
        {
            _cancelRequested = true;
            ButtonCancel.IsEnabled = false;
            StatusTextBlock.Text = "Останавливаю после текущего листа…";
        }
    }
}
