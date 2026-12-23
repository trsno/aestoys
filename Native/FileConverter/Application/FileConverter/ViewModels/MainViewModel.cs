// <copyright file="MainViewModel.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ViewModels
{
    using System.Collections.ObjectModel;
    using System.ComponentModel;
    using System.Linq;
    using System.Windows.Input;

    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.DependencyInjection;
    using CommunityToolkit.Mvvm.Input;

    using FileConverter.ConversionJobs;
    using FileConverter.Services;

    /// <summary>
    /// This class contains properties that the main View can data bind to.
    /// </summary>
    public class MainViewModel : ObservableRecipient
    {
        private string informationMessage;
        private ObservableCollection<ConversionJob> conversionJobs;

        private RelayCommand showSettingsCommand;
        private RelayCommand showDiagnosticsCommand;
        private RelayCommand<CancelEventArgs> closeCommand;
        private RelayCommand<ConversionJob> removeJobCommand;

        /// <summary>
        /// Initializes a new instance of the MainViewModel class.
        /// </summary>
        public MainViewModel()
        {
            IConversionService settingsService = Ioc.Default.GetRequiredService<IConversionService>();
            this.ConversionJobs = new ObservableCollection<ConversionJob>(settingsService.ConversionJobs);

            Application application = Application.Current as Application;
            application.OnApplicationTerminate += this.Application_OnApplicationTerminate;
        }

        public string InformationMessage
        {
            get => this.informationMessage;

            private set
            {
                if (this.SetProperty(ref this.informationMessage, value))
                {
                    this.OnPropertyChanged(nameof(this.Subtitle));
                }
            }
        }

        /// <summary>
        /// Progress of the whole queue (0..1); finished and failed jobs count as complete.
        /// </summary>
        public double OverallProgress
        {
            get
            {
                ConversionJob[] jobs = this.conversionJobs?.ToArray() ?? System.Array.Empty<ConversionJob>();
                if (jobs.Length == 0)
                {
                    return 0;
                }

                double sum = jobs.Sum(job => job.State == ConversionState.Done || job.State == ConversionState.Failed ? 1.0 : job.Progress);
                return sum / jobs.Length;
            }
        }

        /// <summary>
        /// Header caption: the auto-exit countdown when there is one, otherwise "3 of 40 done" for several jobs.
        /// </summary>
        public string Subtitle
        {
            get
            {
                if (!string.IsNullOrEmpty(this.informationMessage))
                {
                    return this.informationMessage;
                }

                ConversionJob[] jobs = this.conversionJobs?.ToArray() ?? System.Array.Empty<ConversionJob>();
                if (jobs.Length < 2)
                {
                    return string.Empty;
                }

                int finished = jobs.Count(job => job.State == ConversionState.Done || job.State == ConversionState.Failed);
                return string.Format(Properties.Resources.ConversionQueueProgress, finished, jobs.Length);
            }
        }

        public ObservableCollection<ConversionJob> ConversionJobs
        {
            get => this.conversionJobs;

            private set
            {
                this.SetProperty(ref this.conversionJobs, value);

                foreach (var job in this.conversionJobs)
                {
                    job.PropertyChanged += this.ConversionJob_PropertyChanged;
                }
            }
        }

        public ICommand ShowSettingsCommand
        {
            get
            {
                if (this.showSettingsCommand == null)
                {
                    this.showSettingsCommand = new RelayCommand(() => Ioc.Default.GetRequiredService<INavigationService>().Show(Pages.Settings));
                }

                return this.showSettingsCommand;
            }
        }

        public ICommand ShowDiagnosticsCommand
        {
            get
            {
                if (this.showDiagnosticsCommand == null)
                {
                    this.showDiagnosticsCommand = new RelayCommand(() => Ioc.Default.GetRequiredService<INavigationService>().Show(Pages.Diagnostics));
                }

                return this.showDiagnosticsCommand;
            }
        }

        public ICommand RemoveJobCommand
        {
            get
            {
                if (this.removeJobCommand == null)
                {
                    this.removeJobCommand = new RelayCommand<ConversionJob>(this.RemoveJob, this.CanRemoveJob);
                }

                return this.removeJobCommand;
            }
        }

        public ICommand CloseCommand
        {
            get
            {
                if (this.closeCommand == null)
                {
                    this.closeCommand = new RelayCommand<CancelEventArgs>(this.Close);
                }

                return this.closeCommand;
            }
        }

        private bool CanRemoveJob(ConversionJob job)
        {
            return job != null && job.State == ConversionState.Ready;
        }

        private void RemoveJob(ConversionJob job)
        {
            if (!this.CanRemoveJob(job))
            {
                return;
            }

            IConversionService conversionService = Ioc.Default.GetRequiredService<IConversionService>();
            conversionService.RemoveConversionJob(job);
            AbandonJob(job);

            this.ConversionJobs.Remove(job);
            job.PropertyChanged -= this.ConversionJob_PropertyChanged;
            this.OnPropertyChanged(nameof(this.Subtitle));
            this.OnPropertyChanged(nameof(this.OverallProgress));
        }

        private static void AbandonJob(ConversionJob job)
        {
            // Not on the UI thread: closing Office takes a moment. A foreground thread, so it also finishes when the app closes.
            Helpers.InstantiateThread("AbandonJob", () =>
            {
                try
                {
                    job.Abandon();
                }
                catch (System.Exception exception)
                {
                    Diagnostics.Debug.Log(exception.ToString());
                }
            }).Start();
        }

        private void Close(CancelEventArgs args)
        {
            // Closing the window stops the conversions: otherwise the process keeps converting the whole queue with no
            // window left to show progress or cancel it.
            IConversionService conversionService = Ioc.Default.GetRequiredService<IConversionService>();
            foreach (ConversionJob job in this.ConversionJobs.ToArray())
            {
                if (job.State == ConversionState.Ready)
                {
                    conversionService.RemoveConversionJob(job);
                    AbandonJob(job);
                }
                else if (job.State == ConversionState.InProgress)
                {
                    job.Cancel();
                }
            }

            INavigationService navigationService = Ioc.Default.GetRequiredService<INavigationService>();
            navigationService.Close(Pages.Main, args != null);
        }

        private void ConversionJob_PropertyChanged(object sender, PropertyChangedEventArgs eventArgs)
        {
            if (eventArgs.PropertyName != "State" && eventArgs.PropertyName != "Progress")
            {
                return;
            }

            if (eventArgs.PropertyName == "State")
            {
                // "Remove from queue" is only allowed for Ready jobs: re-evaluate when a job changes state.
                // State changes come from conversion threads; command state must be updated on the UI thread.
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new System.Action(() =>
                {
                    this.removeJobCommand?.NotifyCanExecuteChanged();
                    this.OnPropertyChanged(nameof(this.Subtitle));
                }));
            }

            this.OnPropertyChanged(nameof(this.ConversionJobs));
            this.OnPropertyChanged(nameof(this.OverallProgress));
        }

        private void Application_OnApplicationTerminate(object sender, ApplicationTerminateArgs eventArgs)
        {
            if (float.IsNaN(eventArgs.RemainingTimeBeforeTermination))
            {
                this.InformationMessage = string.Empty;
                return;
            }

            int remaingingSeconds = (int)eventArgs.RemainingTimeBeforeTermination;

            if (remaingingSeconds >= 2)
            {
                this.InformationMessage = string.Format(Properties.Resources.ApplicationWillTerminateInMultipleSeconds, remaingingSeconds);
            }
            else if (remaingingSeconds == 1)
            {
                this.InformationMessage = Properties.Resources.ApplicationWillTerminateInOneSecond;
            }

            if (remaingingSeconds <= 0)
            {
                this.InformationMessage = Properties.Resources.ApplicationIsTerminating;
            }
        }
    }
}