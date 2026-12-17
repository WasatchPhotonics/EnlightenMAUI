using CommunityToolkit.Maui.Views;
using EnlightenMAUI.ViewModels;
namespace EnlightenMAUI.Popups;

public partial class ExportPopup : Popup
{
	public ExportPopup(SelectionPopupViewModel vm)
	{
		InitializeComponent();
        BindingContext = vm;
    }

    private void exportName_Focused(object sender, FocusEventArgs e)
    {
        exportName.CursorPosition = 0;
        exportName.SelectionLength = exportName.Text.Length;
    }
}