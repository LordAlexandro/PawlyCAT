using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace PawlyCAT.Desktop.Views;

public partial class AgentSettingsView : UserControl
{
    private TextBox? _editableModelTextBox;

    public AgentSettingsView()
    {
        InitializeComponent();

        ModelComboBox.TemplateApplied += OnModelComboBoxTemplateApplied;
        ModelComboBox.DropDownOpened += OnModelComboBoxDropDownChanged;
        ModelComboBox.DropDownClosed += OnModelComboBoxDropDownChanged;
        ModelComboBox.SelectionChanged += OnModelComboBoxSelectionChanged;
    }

    private void OnModelComboBoxTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        _editableModelTextBox = e.NameScope.Find<TextBox>("PART_EditableTextBox");
    }

    private void OnModelComboBoxDropDownChanged(object? sender, EventArgs e) =>
        ClearModelAutoSelection();

    private void OnModelComboBoxSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ClearModelAutoSelection();

    private void ClearModelAutoSelection()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_editableModelTextBox is null)
                return;

            var len = _editableModelTextBox.Text?.Length ?? 0;
            _editableModelTextBox.SelectionStart = len;
            _editableModelTextBox.SelectionEnd = len;
            _editableModelTextBox.CaretIndex = len;
        }, DispatcherPriority.Input);
    }
}
