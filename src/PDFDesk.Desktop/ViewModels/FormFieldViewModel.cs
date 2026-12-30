using CommunityToolkit.Mvvm.ComponentModel;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Interactive UI wrapper around a <see cref="PdfFormField"/> positioned in canvas DIP coordinates.
/// </summary>
public sealed partial class FormFieldViewModel : ViewModelBase
{
    private readonly PdfFormField _model;
    private readonly Action _onChanged;

    public PdfFormFieldType FieldType => _model.FieldType;
    public string Name => _model.Name;
    public Rect2D PdfBounds => _model.PdfBounds;
    public bool IsMultiline => _model.IsMultiline;
    public IReadOnlyList<string> Options => _model.Options;

    public bool IsTextField => FieldType == PdfFormFieldType.TextField;
    public bool IsCheckOrRadio => FieldType is PdfFormFieldType.CheckBox or PdfFormFieldType.RadioButton;
    public bool IsComboBox => FieldType is PdfFormFieldType.ComboBox or PdfFormFieldType.ListBox;

    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;
    [ObservableProperty] private string _value;
    [ObservableProperty] private bool _isChecked;

    public FormFieldViewModel(PdfFormField model, Rect2D canvasRect, Action onChanged)
    {
        _model = model;
        _onChanged = onChanged;
        _x = canvasRect.X;
        _y = canvasRect.Y;
        _width = Math.Max(14, canvasRect.Width);
        _height = Math.Max(14, canvasRect.Height);
        _value = model.Value;
        _isChecked = model.IsChecked;
    }

    partial void OnValueChanged(string value)
    {
        if (_model.Value != value)
        {
            _model.Value = value;
            _onChanged();
        }
    }

    partial void OnIsCheckedChanged(bool value)
    {
        if (_model.IsChecked != value)
        {
            _model.IsChecked = value;
            _onChanged();
        }
    }

    public void UpdateCanvasBounds(Rect2D canvasRect)
    {
        X = canvasRect.X;
        Y = canvasRect.Y;
        Width = Math.Max(14, canvasRect.Width);
        Height = Math.Max(14, canvasRect.Height);
    }

    public PdfFormField ToModel() => _model;
}
