// Copyright NEXTGGTECH. Apache License 2.0.

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace ASLM.Installer.Uninstaller
{
    /// <summary>
    /// Hosts one Windows TaskDialog and dispatches notifications on the thread that displays it.
    /// </summary>
    internal sealed unsafe class NativeTaskDialog(string caption, NativeTaskDialog.Page firstPage)
    {
        // Dialog state

        /// <summary>
        /// Identifier returned by the standard Cancel button.
        /// </summary>
        private const int CancelButtonId = 2;

        /// <summary>
        /// Identifier of the standard Close button on result and progress pages.
        /// </summary>
        private const int CloseButtonId = 8;

        /// <summary>
        /// Page currently displayed by the native window.
        /// </summary>
        private Page _page = firstPage;

        /// <summary>
        /// Page sent to Windows and awaiting the navigation notification.
        /// </summary>
        private Page? _nextPage;

        /// <summary>
        /// Handle of the live dialog window, supplied by its callback.
        /// </summary>
        private nint _window;

        /// <summary>
        /// Managed state passed to both the initial page and pages created by navigation.
        /// </summary>
        private nint _callbackData;

        /// <summary>
        /// Exception saved for propagation after the native dialog closes.
        /// </summary>
        private ExceptionDispatchInfo? _callbackError;


        // Dialog operations

        /// <summary>
        /// Runs the native modal dialog and returns the last selected button.
        /// </summary>
        public int Show()
        {
            var handle = GCHandle.Alloc(this);
            _callbackData = GCHandle.ToIntPtr(handle);
            try
            {
                var button = SendPage(_page, navigate: false);
                _callbackError?.Throw();
                return button;
            }
            finally
            {
                handle.Free();
            }
        }

        /// <summary>
        /// Replaces the controls of the open dialog with another page.
        /// </summary>
        public void Navigate(Page page)
        {
            SendPage(page, navigate: true);
        }

        /// <summary>
        /// Updates the content and progress bar on the active page.
        /// </summary>
        public void SetProgress(UninstallProgress progress)
        {
            fixed (char* content = progress.Message)
            {
                SendMessage(_window, Message.SetContent, 0, (nint)content);
            }
            SendMessage(_window, Message.SetProgress, (nuint)progress.Percent, 0);
        }

        /// <summary>
        /// Marshals a page for one synchronous Win32 call, which copies the configuration during navigation.
        /// </summary>
        private int SendPage(Page page, bool navigate)
        {
            var strings = new List<nint>();

            // These allocations must survive the native call, including any callbacks it invokes.
            nint Store(string? value)
            {
                if (value is null)
                {
                    return 0;
                }

                var pointer = Marshal.StringToCoTaskMemUni(value);
                strings.Add(pointer);
                return pointer;
            }

            var buttons = stackalloc ButtonConfig[page.Buttons.Length];
            try
            {
                for (var index = 0; index < page.Buttons.Length; index++)
                {
                    var button = page.Buttons[index];
                    buttons[index] = new ButtonConfig(button.Id, Store(button.Text));
                }

                // Use the system's standard buttons, icons and default screen positioning.
                var flags = page.ProgressFlags;
                if (page.AllowCancel) flags |= PageFlags.AllowCancel;
                if (page.CommandLinks) flags |= PageFlags.CommandLinks;
                if (page.Tick is not null) flags |= PageFlags.CallbackTimer;

                var config = new DialogConfig
                {
                    Size = (uint)sizeof(DialogConfig),
                    Flags = flags,
                    CommonButtons = page.AllowCancel ? CommonButton.Cancel : CommonButton.Close,
                    Title = Store(caption),
                    Icon = page.Icon,
                    Instruction = Store(page.Heading),
                    Content = Store(page.Text),
                    ButtonCount = page.Buttons.Length,
                    Buttons = page.Buttons.Length > 0 ? buttons : null,
                    ExpandedInformation = Store(page.Details),
                    ExpandedControlText = page.Details is null ? 0 : Store("Hide details"),
                    CollapsedControlText = page.Details is null ? 0 : Store("Show details"),
                    Footer = Store(page.Footer),
                    FooterIcon = page.Footer is null ? 0 : WarningIcon,
                    Callback = &ReceiveNotification,
                    CallbackData = _callbackData
                };

                if (navigate)
                {
                    // Windows switches the active page when it delivers TDN_NAVIGATED.
                    _nextPage = page;
                    SendMessage(_window, Message.Navigate, 0, (nint)(&config));
                    return 0;
                }

                Marshal.ThrowExceptionForHR(TaskDialogIndirect(&config, out var selected, 0, 0));
                return selected;
            }
            finally
            {
                foreach (var pointer in strings)
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }


        // Notifications

        /// <summary>
        /// Converts the native callback data back to its dialog and contains exceptions at the interop boundary.
        /// </summary>
        [UnmanagedCallersOnly]
        private static int ReceiveNotification(nint window, Notification notification, nuint parameter, nint _, nint data)
        {
            var dialog = (NativeTaskDialog)GCHandle.FromIntPtr(data).Target!;
            try
            {
                return dialog.HandleNotification(window, notification, parameter);
            }
            catch (Exception ex)
            {
                dialog._callbackError = ExceptionDispatchInfo.Capture(ex);
                var button = (nuint)(dialog._page.AllowCancel ? CancelButtonId : CloseButtonId);
                PostMessage(window, Message.EnableButton, button, 1);
                PostMessage(window, Message.ClickButton, button, 0);
                return 1;
            }
        }

        /// <summary>
        /// Acknowledges navigation, updates the current page or decides whether a button closes the dialog.
        /// </summary>
        private int HandleNotification(nint window, Notification notification, nuint parameter)
        {
            if (_callbackError is not null)
            {
                return 0;
            }

            switch (notification)
            {
                case Notification.Created:
                case Notification.Navigated:
                    _window = window;
                    if (notification == Notification.Navigated)
                    {
                        _page = _nextPage!;
                        _nextPage = null;
                    }
                    InitializePage();
                    break;
                case Notification.ButtonClicked:
                    // S_FALSE keeps Windows from closing the window after an action that navigates it.
                    return _nextPage is not null || _page.DisableClose ||
                           _page.HandleButton?.Invoke(this, (int)parameter) == true ? 1 : 0;
                case Notification.Timer:
                    if (_nextPage is null)
                    {
                        _page.Tick?.Invoke(this);
                    }
                    break;
            }

            return 0;
        }

        /// <summary>
        /// Applies properties that require a live window and starts any work tied to the page.
        /// </summary>
        private void InitializePage()
        {
            if (_page.ShieldButtonId is int shieldButton)
            {
                SendMessage(_window, Message.SetElevationShield, (nuint)shieldButton, 1);
            }
            if (_page.DisableClose)
            {
                SendMessage(_window, Message.EnableButton, CloseButtonId, 0);
            }
            if (_page.ProgressFlags == PageFlags.MarqueeProgress)
            {
                SendMessage(_window, Message.StartMarquee, 1, 0);
            }

            _page.Opened?.Invoke();
        }


        // Page data

        /// <summary>
        /// Resource identifier for the standard warning icon.
        /// </summary>
        public const int WarningIcon = 0xFFFF;

        /// <summary>
        /// Resource identifier for the standard error icon.
        /// </summary>
        public const int ErrorIcon = 0xFFFE;

        /// <summary>
        /// Describes a task dialog page and the callbacks it uses while visible.
        /// </summary>
        internal sealed record Page(string Heading)
        {
            /// <summary>
            /// Text below the heading.
            /// </summary>
            public string? Text { get; init; }

            /// <summary>
            /// Text in the expandable details section.
            /// </summary>
            public string? Details { get; init; }

            /// <summary>
            /// Optional warning below the main content.
            /// </summary>
            public string? Footer { get; init; }

            /// <summary>
            /// Resource identifier of the main system icon, or zero to omit it.
            /// </summary>
            public int Icon { get; init; }

            /// <summary>
            /// Custom buttons displayed before the standard button.
            /// </summary>
            public Button[] Buttons { get; init; } = [];

            /// <summary>
            /// Displays custom buttons as command links with optional descriptions.
            /// </summary>
            public bool CommandLinks { get; init; }

            /// <summary>
            /// Uses a Cancel button and lets Escape or the title-bar button cancel.
            /// </summary>
            public bool AllowCancel { get; init; }

            /// <summary>
            /// Keeps the dialog open while background work is in progress.
            /// </summary>
            public bool DisableClose { get; init; }

            /// <summary>
            /// Identifies the action that displays a UAC shield.
            /// </summary>
            public int? ShieldButtonId { get; init; }

            /// <summary>
            /// Selects the native progress bar style.
            /// </summary>
            public PageFlags ProgressFlags { get; init; }

            /// <summary>
            /// Starts page-specific work after the controls are created.
            /// </summary>
            public Action? Opened { get; init; }

            /// <summary>
            /// Reads worker state during the native dialog timer callback.
            /// </summary>
            public Action<NativeTaskDialog>? Tick { get; init; }

            /// <summary>
            /// Handles a custom action and returns true to keep the dialog open.
            /// </summary>
            public Func<NativeTaskDialog, int, bool>? HandleButton { get; init; }
        }

        /// <summary>
        /// Pairs a task dialog action ID with its button or command link text.
        /// </summary>
        internal readonly record struct Button(int Id, string Text);


        // Win32 interop

        /// <summary>
        /// Flags controlling the native page layout and notifications.
        /// </summary>
        [Flags]
        internal enum PageFlags
        {
            /// <summary>
            /// Lets standard system actions cancel the dialog.
            /// </summary>
            AllowCancel = 0x0008,
            /// <summary>
            /// Renders custom buttons as command links.
            /// </summary>
            CommandLinks = 0x0010,
            /// <summary>
            /// Displays a progress bar with a range.
            /// </summary>
            Progress = 0x0200,
            /// <summary>
            /// Displays a marquee progress bar.
            /// </summary>
            MarqueeProgress = 0x0400,
            /// <summary>
            /// Enables the native dialog timer.
            /// </summary>
            CallbackTimer = 0x0800
        }

        /// <summary>
        /// Standard buttons used by the uninstaller.
        /// </summary>
        private enum CommonButton
        {
            /// <summary>
            /// Displays the system Cancel button.
            /// </summary>
            Cancel = 0x0008,
            /// <summary>
            /// Displays the system Close button.
            /// </summary>
            Close = 0x0020
        }

        /// <summary>
        /// Notifications received from the task dialog.
        /// </summary>
        private enum Notification : uint
        {
            /// <summary>
            /// Initial controls are ready.
            /// </summary>
            Created = 0,
            /// <summary>
            /// Replacement controls are ready.
            /// </summary>
            Navigated = 1,
            /// <summary>
            /// A button was activated.
            /// </summary>
            ButtonClicked = 2,
            /// <summary>
            /// The native timer fired.
            /// </summary>
            Timer = 4
        }

        /// <summary>
        /// Window messages that update the native task dialog.
        /// </summary>
        private enum Message : uint
        {
            /// <summary>
            /// Replaces the current page.
            /// </summary>
            Navigate = 0x0400 + 101,
            /// <summary>
            /// Activates a button by ID.
            /// </summary>
            ClickButton = 0x0400 + 102,
            /// <summary>
            /// Sets the current progress position.
            /// </summary>
            SetProgress = 0x0400 + 106,
            /// <summary>
            /// Starts the marquee animation.
            /// </summary>
            StartMarquee = 0x0400 + 107,
            /// <summary>
            /// Sets the content text and allows relayout.
            /// </summary>
            SetContent = 0x0400 + 108,
            /// <summary>
            /// Enables or disables a button.
            /// </summary>
            EnableButton = 0x0400 + 111,
            /// <summary>
            /// Shows the elevation shield for a button.
            /// </summary>
            SetElevationShield = 0x0400 + 115
        }

        /// <summary>
        /// Mirrors TASKDIALOG_BUTTON, which uses one-byte packing in the Windows SDK.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private readonly struct ButtonConfig(int id, nint text)
        {
            /// <summary>
            /// Value reported when the button is activated.
            /// </summary>
            public readonly int Id = id;

            /// <summary>
            /// Pointer to the UTF-16 button label.
            /// </summary>
            public readonly nint Text = text;
        }

        /// <summary>
        /// Mirrors the packed TASKDIALOGCONFIG layout, including unused fields between those ASLM uses.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DialogConfig
        {
            /// <summary>
            /// Size of the configuration in bytes.
            /// </summary>
            public uint Size;

            /// <summary>
            /// Optional owner window.
            /// </summary>
            public nint Owner;

            /// <summary>
            /// Optional instance containing non-system resources.
            /// </summary>
            public nint Instance;

            /// <summary>
            /// Flags for the active page.
            /// </summary>
            public PageFlags Flags;

            /// <summary>
            /// Standard button flags.
            /// </summary>
            public CommonButton CommonButtons;

            /// <summary>
            /// Pointer to the window caption.
            /// </summary>
            public nint Title;

            /// <summary>
            /// Resource identifier of the main icon.
            /// </summary>
            public nint Icon;

            /// <summary>
            /// Pointer to the heading.
            /// </summary>
            public nint Instruction;

            /// <summary>
            /// Pointer to the body text.
            /// </summary>
            public nint Content;

            /// <summary>
            /// Number of custom buttons.
            /// </summary>
            public int ButtonCount;

            /// <summary>
            /// Pointer to the custom button array.
            /// </summary>
            public ButtonConfig* Buttons;

            /// <summary>
            /// Optional default button ID.
            /// </summary>
            public int DefaultButton;

            /// <summary>
            /// Number of radio buttons.
            /// </summary>
            public int RadioButtonCount;

            /// <summary>
            /// Optional radio button array.
            /// </summary>
            public nint RadioButtons;

            /// <summary>
            /// Optional default radio button ID.
            /// </summary>
            public int DefaultRadioButton;

            /// <summary>
            /// Optional checkbox label.
            /// </summary>
            public nint VerificationText;

            /// <summary>
            /// Pointer to the expandable details.
            /// </summary>
            public nint ExpandedInformation;

            /// <summary>
            /// Pointer to the label displayed while details are expanded.
            /// </summary>
            public nint ExpandedControlText;

            /// <summary>
            /// Pointer to the label displayed while details are collapsed.
            /// </summary>
            public nint CollapsedControlText;

            /// <summary>
            /// Resource identifier of the footer icon.
            /// </summary>
            public nint FooterIcon;

            /// <summary>
            /// Pointer to the footer text.
            /// </summary>
            public nint Footer;

            /// <summary>
            /// Receives native dialog notifications.
            /// </summary>
            public delegate* unmanaged<nint, Notification, nuint, nint, nint, int> Callback;

            /// <summary>
            /// Handle that roots the managed dialog during callbacks.
            /// </summary>
            public nint CallbackData;

            /// <summary>
            /// Optional width in dialog units.
            /// </summary>
            public uint Width;
        }

        /// <summary>
        /// Opens a modal Windows task dialog with the supplied initial page.
        /// </summary>
        [DllImport("comctl32.dll", ExactSpelling = true)]
        private static extern int TaskDialogIndirect(DialogConfig* config, out int button, nint radio, nint verification);

        /// <summary>
        /// Sends a task dialog message synchronously on the window thread.
        /// </summary>
        [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
        private static extern nint SendMessage(nint window, Message message, nuint parameter, nint data);

        /// <summary>
        /// Queues a task dialog message to run after the current native callback.
        /// </summary>
        [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
        private static extern int PostMessage(nint window, Message message, nuint parameter, nint data);
    }
}
