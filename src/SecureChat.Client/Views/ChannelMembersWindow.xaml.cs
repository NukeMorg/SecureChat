using System.Collections.Generic;
using System.Windows;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Client.ViewModels;

namespace SecureChat.Client.Views;

/// <summary>Окно управления участниками и администраторами канала/группы.</summary>
public partial class ChannelMembersWindow : Window
{
    private readonly ChannelMembersViewModel _vm;

    public ChannelMembersWindow(
        ChannelItem channel,
        int selfUserId,
        bool isServerAdmin,
        IEnumerable<ContactItem> contacts,
        INetworkService network,
        IChannelKeyService channelKeys,
        IDialogService dialogs,
        System.Action? onMembershipChanged = null)
    {
        InitializeComponent();
        _vm = new ChannelMembersViewModel(channel, selfUserId, isServerAdmin, contacts, network, channelKeys, dialogs);
        DataContext = _vm;

        _vm.CloseRequested += (_, _) => Close();
        if (onMembershipChanged != null)
            _vm.MembershipChanged += (_, _) => onMembershipChanged();

        // подписки VM на события сети живут только пока окно открыто
        Closed += (_, _) => _vm.Detach();

        Loaded += async (_, _) => await _vm.LoadAsync();
    }
}
