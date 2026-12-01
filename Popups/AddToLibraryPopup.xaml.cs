using CommunityToolkit.Maui.Views;
using EnlightenMAUI.ViewModels;

namespace EnlightenMAUI.Popups;

public partial class AddToLibraryPopup : Popup
{
	public AddToLibraryPopup(SaveSpectrumPopupViewModel vm)
	{
		InitializeComponent();
        BindingContext = vm;
    }

    private void saveEntry_Focused(object sender, FocusEventArgs e)
    {
        saveEntry.CursorPosition = 0;
        saveEntry.SelectionLength = saveEntry.Text.Length;
    }
}