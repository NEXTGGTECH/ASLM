// Copyright NEXTGGTECH. Apache License 2.0.

using System.Text;
using static ASLM.Installer.Uninstaller.NativeTaskDialog;

namespace ASLM.Installer.Uninstaller
{
    /// <summary>
    /// Shows the uninstaller as Windows task dialogs: the choice for whom ASLM is removed, the programs that must
    /// close first, the progress, and the result. One removal runs in a single dialog that moves between its pages.
    /// </summary>
    internal sealed class UninstallDialog
    {
        // Constants

        /// <summary>
        /// Title of every uninstaller dialog.
        /// </summary>
        private const string Caption = "ASLM Uninstaller";

        /// <summary>
        /// Custom button for removing data of the current user.
        /// </summary>
        private const int OnlyForMe = 100;

        /// <summary>
        /// Custom button for removing the shared installation and data of every user.
        /// </summary>
        private const int ForAllUsers = 101;

        /// <summary>
        /// Custom button for closing programs that hold installed files.
        /// </summary>
        private const int ClosePrograms = 102;

        /// <summary>
        /// Custom button for rechecking which processes are still running.
        /// </summary>
        private const int CheckAgain = 103;

        /// <summary>
        /// Most entries listed per group on the result page; the rest are only counted.
        /// </summary>
        private const int MaxListedEntries = 30;

        /// <summary>
        /// Time the running programs together get to close on their own before they are terminated.
        /// </summary>
        private static readonly TimeSpan CloseGracePeriod = TimeSpan.FromSeconds(10);


        // Dependencies and state

        /// <summary>
        /// Service that plans and performs the removal.
        /// </summary>
        private readonly UninstallerService _service;

        /// <summary>
        /// Installation that is removed.
        /// </summary>
        private readonly AslmInstallation _installation;

        /// <summary>
        /// Whether the removal of the current dialog ran to its end.
        /// </summary>
        private bool _removed;


        // Initialization

        /// <summary>
        /// Creates the dialogs for one installation.
        /// </summary>
        public UninstallDialog(UninstallerService service, AslmInstallation installation)
        {
            _service = service;
            _installation = installation;
        }


        // Scope choice

        /// <summary>
        /// Asks for whom ASLM is removed.
        /// </summary>
        /// <param name="notice">Note below the choice, such as why the last attempt stopped; null for none.</param>
        /// <returns>The chosen scope, or null when the user cancelled.</returns>
        public UninstallScope? AskScope(string? notice)
        {
            // The current user's folder is shown so the user sees what "only for me" deletes.
            var userAppPath = _service.CreatePlan(_installation, UninstallScope.CurrentUser).Users[0].UserAppPath;
            var details = new StringBuilder()
                .AppendLine($"Installation folder: {_installation.SharedInstallPath}")
                .Append($"Your ASLM folder: {userAppPath ?? "none"}")
                .ToString();

            // Text after the newline is the description of a native command link.
            var page = new Page("Remove ASLM")
            {
                Text = "Choose for whom ASLM is removed. Deleted data cannot be restored.",
                Buttons =
                [
                    new(OnlyForMe, "Only for me\nDeletes your ASLM folder with your settings, accounts, engines, "
                        + "models and modules. ASLM stays installed for the other users."),
                    new(ForAllUsers, "For all users\nDeletes ASLM from this computer together with the ASLM folders "
                        + "of every user.")
                ],
                CommandLinks = true,
                ShieldButtonId = UninstallerLaunch.IsElevated() ? null : ForAllUsers,
                Details = details,
                Footer = notice,
                AllowCancel = true
            };

            return new NativeTaskDialog(Caption, page).Show() switch
            {
                OnlyForMe => UninstallScope.CurrentUser,
                ForAllUsers => UninstallScope.AllUsers,
                _ => null
            };
        }


        // Removal

        /// <summary>
        /// Removes ASLM for a scope: asks to close the programs that hold its files, then shows the progress and the
        /// result in the same dialog.
        /// </summary>
        /// <returns>True when the removal ran to its end, even when some entries wait for a restart.</returns>
        public bool Remove(UninstallScope scope)
        {
            var plan = _service.CreatePlan(_installation, scope);
            _removed = false;
            new NativeTaskDialog(Caption, CreateCheckedPage(plan)).Show();
            return _removed;
        }

        /// <summary>
        /// Checks for running programs and returns the page that follows: the list of programs when some still run,
        /// otherwise the progress page that starts the removal.
        /// </summary>
        private Page CreateCheckedPage(UninstallPlan plan)
        {
            var blocking = _service.FindBlockingProcesses(plan);
            return blocking.Count > 0
                ? CreateProcessesPage(plan, blocking)
                : CreateProgressPage(plan);
        }

        /// <summary>
        /// Creates the page that lists the programs holding files of the installation, with actions to close them
        /// or to check again after the user closed them.
        /// </summary>
        private Page CreateProcessesPage(UninstallPlan plan, IReadOnlyList<BlockingProcess> blocking)
        {
            return new Page("Close ASLM first")
            {
                Text = "These programs use files that are removed:" + Environment.NewLine
                    + string.Join(Environment.NewLine, blocking.Select(process => $"{process.Name} (process {process.Id})")),
                Icon = WarningIcon,
                Buttons = [new(ClosePrograms, "Close programs"), new(CheckAgain, "Check again")],
                Details = string.Join(Environment.NewLine, blocking.Select(process => process.ExecutablePath)),
                AllowCancel = true,
                HandleButton = (dialog, button) =>
                {
                    switch (button)
                    {
                        case ClosePrograms:
                            dialog.Navigate(CreateClosingPage(plan, blocking));
                            return true;
                        case CheckAgain:
                            NavigateSafely(dialog, () => CreateCheckedPage(plan));
                            return true;
                        default:
                            return false;
                    }
                }
            };
        }

        /// <summary>
        /// Closes processes in the background and rechecks them once the worker finishes.
        /// </summary>
        private Page CreateClosingPage(UninstallPlan plan, IReadOnlyList<BlockingProcess> blocking)
        {
            Task? work = null;
            return new Page("Closing programs...")
            {
                ProgressFlags = PageFlags.MarqueeProgress,
                DisableClose = true,
                Opened = () => work = Task.Run(() => _service.CloseProcesses(blocking, CloseGracePeriod)),
                Tick = dialog =>
                {
                    if (work is { IsCompleted: true })
                    {
                        NavigateSafely(dialog, () =>
                        {
                            work.GetAwaiter().GetResult();
                            return CreateCheckedPage(plan);
                        });
                    }
                }
            };
        }

        /// <summary>
        /// Creates the page that runs the removal once it is shown and then moves on to the result.
        /// </summary>
        private Page CreateProgressPage(UninstallPlan plan)
        {
            var progress = new RemovalProgress();
            Task<UninstallResult>? work = null;

            // Only the native window thread applies progress and navigates to the result.
            return new Page("Removing ASLM...")
            {
                Text = "Preparing removal...",
                ProgressFlags = PageFlags.Progress,
                DisableClose = true,
                Opened = () => work = Task.Run(() => _service.Uninstall(plan, progress)),
                Tick = dialog =>
                {
                    if (work is { IsCompleted: true })
                    {
                        NavigateSafely(dialog, () =>
                        {
                            var result = work.GetAwaiter().GetResult();
                            _removed = true;
                            return CreateResultPage(plan, result);
                        });
                    }
                    else if (progress.TakeLatest() is { } update)
                    {
                        dialog.SetProgress(update);
                    }
                }
            };
        }

        /// <summary>
        /// Creates the page that reports the result and lists the entries that wait for a restart or stayed.
        /// </summary>
        private static Page CreateResultPage(UninstallPlan plan, UninstallResult result)
        {
            var forCurrentUser = plan.Scope == UninstallScope.CurrentUser;
            if (result.NotRemoved.Count > 0)
            {
                return new Page(forCurrentUser ? "ASLM has been partly removed for you" : "ASLM has been partly removed")
                {
                    Icon = WarningIcon,
                    Text = "Some items could not be deleted. Close the programs that use them and delete the items "
                        + "listed in the details.",
                    Details = FormatEntries(result)
                };
            }

            var page = new Page(forCurrentUser ? "ASLM has been removed for you" : "ASLM has been removed");
            return result.IsComplete
                ? page
                : page with
                {
                    Text = "Some files are in use. Windows deletes them when the computer restarts.",
                    Details = FormatEntries(result)
                };
        }

        /// <summary>
        /// Creates the page that reports a removal that stopped with an error.
        /// </summary>
        private static Page CreateErrorPage(string message)
        {
            return new Page("ASLM could not be removed") { Text = message, Icon = ErrorIcon };
        }


        // Errors

        /// <summary>
        /// Shows an error that stops the uninstaller before any removal starts.
        /// </summary>
        public static void ShowError(string message)
        {
            var page = new Page("ASLM cannot be uninstalled") { Text = message, Icon = ErrorIcon };
            new NativeTaskDialog(Caption, page).Show();
        }


        // Page helpers

        /// <summary>
        /// Moves from one page to the page that a function creates; an error while creating it moves to the error
        /// page instead, so an event handler never ends with an unhandled exception.
        /// </summary>
        private static void NavigateSafely(NativeTaskDialog dialog, Func<Page> createNext)
        {
            Page next;
            try
            {
                next = createNext();
            }
            catch (Exception ex)
            {
                next = CreateErrorPage(ex.Message);
            }

            dialog.Navigate(next);
        }

        /// <summary>
        /// Lists the entries that wait for a restart and the entries that stayed, each group cut to a readable length.
        /// </summary>
        private static string FormatEntries(UninstallResult result)
        {
            var builder = new StringBuilder();
            AppendGroup(builder, "Deleted when the computer restarts:", result.ScheduledForReboot);
            AppendGroup(builder, "Not deleted:", result.NotRemoved);
            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Appends one titled group of entries; an empty group is left out.
        /// </summary>
        private static void AppendGroup(StringBuilder builder, string title, IReadOnlyList<string> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }

            builder.AppendLine(title);
            foreach (var entry in entries.Take(MaxListedEntries))
            {
                builder.AppendLine(entry);
            }

            if (entries.Count > MaxListedEntries)
            {
                builder.AppendLine($"... and {entries.Count - MaxListedEntries} more");
            }

            builder.AppendLine();
        }

        /// <summary>
        /// Passes the most recent report from the removal worker to the native dialog timer.
        /// </summary>
        private sealed class RemovalProgress : IProgress<UninstallProgress>
        {
            /// <summary>
            /// Report waiting for the window thread to render it.
            /// </summary>
            private UninstallProgress? _latest;

            /// <summary>
            /// Publishes an update from the removal worker.
            /// </summary>
            public void Report(UninstallProgress value)
            {
                Interlocked.Exchange(ref _latest, value);
            }

            /// <summary>
            /// Returns an update once so the dialog only redraws when progress changes.
            /// </summary>
            public UninstallProgress? TakeLatest()
            {
                return Interlocked.Exchange(ref _latest, null);
            }
        }
    }
}
