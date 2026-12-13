// Only Windows/XAML and animation surfaces are adapted; both frame implementations are linked unchanged.
namespace BiliCopilot.UI.Accounts
{
    internal sealed class AccountSession
    {
        public static AccountSession? Find(object owner) => null;

        public T Create<T>(Func<T> create) => create();
    }

    internal sealed class AccountCoordinator
    {
        public AccountSession? Current { get; set; }
    }
}
namespace BiliCopilot.UI
{
    internal static class GlobalDependencies
    {
        public static Accounts.AccountCoordinator Accounts { get; } = new();
    }
}
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public class UIElement
    {
        public Visibility Visibility { get; set; }
        public CommunityToolkit.WinUI.Animations.ImplicitAnimationSet? ShowAnimations { get; set; }
        public CommunityToolkit.WinUI.Animations.ImplicitAnimationSet? HideAnimations { get; set; }
    }
}
namespace CommunityToolkit.WinUI.Animations
{
    public sealed class OpacityAnimation
    {
        public TimeSpan Duration { get; set; }
        public double From { get; set; }
        public double To { get; set; }
    }
    public sealed class TranslationAnimation
    {
        public TimeSpan Duration { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
    }
    public sealed class ImplicitAnimationSet : List<object> { }
    public static class Implicit
    {
        public static void SetShowAnimations(UIElement element, ImplicitAnimationSet? animations)
            => element.ShowAnimations = animations;

        public static void SetHideAnimations(UIElement element, ImplicitAnimationSet? animations)
            => element.HideAnimations = animations;
    }
}
namespace BiliCopilot.UI.Controls
{
    public sealed class NavigationTestChildren : List<UIElement>
    {
        public void Move(uint from, uint to)
        {
            var item = this[(int)from];
            RemoveAt((int)from);
            Insert((int)to, item);
        }
    }
    public sealed class NavigationTestGrid { public NavigationTestChildren Children { get; } = new(); }
    public sealed partial class MainFrame
    {
        private NavigationTestGrid RootGrid { get; } = new();
        private void InitializeComponent() { }
    }
    public sealed partial class OverlayFrame
    {
        private NavigationTestGrid RootGrid { get; } = new();
        private void InitializeComponent() { }
    }
}
namespace BiliCopilot.UI.Pages
{
    public class NavigationTestPage : Microsoft.UI.Xaml.Controls.Page, IParameterPage, IInitializePage, ViewModels.View.ICancelPageViewModel
    {
        public object? Parameter { get; private set; }
        public int InitializeCount { get; private set; }
        public int CancelCount { get; private set; }
        public void SetParameter(object? parameter) => Parameter = parameter;
        public void Initialize() => InitializeCount++;
        public void CancelLoading() => CancelCount++;
    }
    public sealed class PopularPage : NavigationTestPage
    {
        public static AsyncLocal<Exception?> ConstructorFailure { get; } = new();
        public PopularPage()
        {
            if (ConstructorFailure.Value is { } failure) { throw failure; }
        }
    }
    public sealed class MomentPage : NavigationTestPage { }
    public sealed class VideoPartitionPage : NavigationTestPage { }
    public sealed class LivePartitionPage : NavigationTestPage { }
    public sealed class AnimePage : NavigationTestPage { }
    public sealed class CinemaPage : NavigationTestPage { }
    public sealed class ArticlePartitionPage : NavigationTestPage { }
    public sealed class MessagePage : NavigationTestPage { }
    public sealed class DownloadPage : NavigationTestPage { }
    public sealed class SettingsPage : NavigationTestPage
    {
        public int BackNavigationCount { get; private set; }

        internal bool TryNavigateBack()
        {
            BackNavigationCount++;
            return true;
        }
    }
 }
namespace BiliCopilot.UI.Pages.Overlay
{
    public sealed class ArticleReaderPage : NavigationTestPage { }
    public sealed class FansPage : NavigationTestPage { }
    public sealed class FavoritesPage : NavigationTestPage { }
    public sealed class FollowsPage : NavigationTestPage { }
    public sealed class ListeningWorkspacePage : NavigationTestPage { }

    public sealed class HistoryPage : NavigationTestPage { public NavigationSearchTarget ViewModel { get; } = new(); }
#if !SEARCH_RECOVERY_INVESTIGATION
    public sealed class SearchPage : NavigationTestPage { public NavigationSearchTarget ViewModel { get; } = new(); }
#endif
    public sealed class UserSpacePage : NavigationTestPage, IRetainedOverlayPage { public NavigationSearchTarget ViewModel { get; } = new(); }
    public sealed class PgcDetailPage : NavigationTestPage { }
    public sealed class CollectionDetailPage : NavigationTestPage { }
    public sealed class ViewLaterPage : NavigationTestPage { }
}
