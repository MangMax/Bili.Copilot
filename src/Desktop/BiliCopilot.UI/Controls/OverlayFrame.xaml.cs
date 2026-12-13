// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Pages;
using BiliCopilot.UI.ViewModels.View;
using CommunityToolkit.WinUI.Animations;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls;

public sealed partial class OverlayFrame : LayoutUserControlBase
{
    // ¿É¼ûµÄ·µ»ØÕ»£»±»·µ»ØµÄÒ³Ãæ¿ÉÄÜÈÔÁôÔÚ RootGrid.Children ÀïµÈ´ı¸´ÓÃ£¬²»ËãÕ»µÄÒ»²¿·Ö.
    private readonly List<UIElement> _backStack = new();

    public OverlayFrame() => InitializeComponent();

    internal event EventHandler? CurrentContentChanged;

    public List<object> GetBackStack()
        => [.. _backStack];

    public void ClearBackStack()
    {
        foreach (var page in RootGrid.Children.OfType<ICancelPageViewModel>())
        {
            page.CancelLoading();
        }

        _backStack.Clear();
        RootGrid.Children.Clear();
        CurrentContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoBack()
    {
        if (_backStack.Count > 0)
        {
            var removed = _backStack[^1];
            _backStack.RemoveAt(_backStack.Count - 1);
            removed.Visibility = Visibility.Collapsed;

            // ÉùÃ÷±£ÁôµÄÒ³Ãæ¹Ø±ÕºóÁôÔÚÊÓ¾õÊ÷Àï¸´ÓÃ£¬ÆäËûÒ³Ãæ·µ»Ø¼´ÒÆ³ı.
            if (removed is not IRetainedOverlayPage)
            {
                RootGrid.Children.Remove(removed);
            }
            else
            {
                var index = RootGrid.Children.IndexOf(removed);
                if (index >= 0 && RootGrid.Children.Count > 1)
                {
                    // Å²µ½×îºó£¬±£³Ö¿É¼ûÕ»µÄË³Ğò.
                    RootGrid.Children.Move(Convert.ToUInt32(index), Convert.ToUInt32(RootGrid.Children.Count - 1));
                }
            }
        }

        // Èç¹û»¹ÓĞÔªËØ£¬Ôò½«×îºóÒ»¸öÔªËØÉèÖÃÎª¿É¼û
        if (_backStack.Count > 0)
        {
            foreach (var child in _backStack)
            {
                child.Visibility = Visibility.Collapsed;
            }

            _backStack[^1].Visibility = Visibility.Visible;
        }

        CurrentContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NavigateTo(Type pageType, object? parameter = null, bool animateIn = true)
    {
        if (pageType is null)
        {
            return;
        }

        // Í¬Ò»µ¼º½Ö»´´½¨Ò»¶Ô¹ı¶É£¬ĞÂ½¨Óë¸´ÓÃµÄÒ³Ãæ¶¼ÖØĞÂÓ¦ÓÃ£¬Çå¿ÕºóÒ²ÄÜ»Ö¸´.
        var showSet = new ImplicitAnimationSet
        {
            new OpacityAnimation
            {
                Duration = TimeSpan.FromMilliseconds(250),
                From = 0,
                To = 1,
            },
            new TranslationAnimation
            {
                Duration = TimeSpan.FromMilliseconds(300),
                From = "0,24,0",
                To = "0,0,0",
            },
        };
        var hideSet = new ImplicitAnimationSet
        {
            new OpacityAnimation
            {
                Duration = TimeSpan.FromMilliseconds(100),
                From = 1,
                To = 0,
            },
        };

        // ÒÖÖÆµ­ÈëÊ±ÈÔÒª¹ÒÒ»¸öÁãÊ±³¤ÏÔÊ¾¶¯»­£ºÉÏÒ»´ÎÒş²Ø¶¯»­»á°Ñ²»Í¸Ã÷¶ÈÍ£ÔÚ 0£¬
        // Ö»°ÑÏÔÊ¾¶¯»­ÉèÎª null µÄ»°£¬¸´ÓÃµÄÒ³Ãæ»áÕûÒ³Í¸Ã÷£¨ÔªËØÔÚ¡¢»­ÃæÊÇ¿ÕµÄ£©.
        var instantSet = new ImplicitAnimationSet
        {
            new OpacityAnimation
            {
                Duration = TimeSpan.FromMilliseconds(1),
                // å¤´åƒä¸²è”é¦–å¸§å°±è¦å¯è§ï¼ŒåŒæ—¶è¦†ç›–ä¸Šæ¬¡éšè—ç•™ä¸‹çš„é€æ˜åº¦ã€‚
                From = pageType == typeof(Pages.Overlay.UserSpacePage) ? 1 : 0,
                To = 1,
            },
        };
        UIElement? targetElement = null;

        // ²éÕÒÊÇ·ñÒÑ´æÔÚ¸ÃÀàĞÍµÄ¿Ø¼ş
        foreach (var item in RootGrid.Children)
        {
            if (item.GetType() == pageType)
            {
                targetElement = item;
                // Èç¹ûÊµÏÖÁË IMainFramePage£¬Ôòµ÷ÓÃ SetParameter
                if (item is IParameterPage mainFramePage)
                {
                    mainFramePage.SetParameter(parameter);
                }
            }
        }

        if (targetElement == null)
        {
            // Î´ÕÒµ½£¬´´½¨ĞÂÊµÀı
            var element = AccountSession.Find(this) is { } session
                ? session.Create(() => NavigationPageFactory.Create(pageType))
                : NavigationPageFactory.Create(pageType);
            targetElement = element;
            // Èç¹ûÊµÏÖÁË IMainFramePage£¬Ôòµ÷ÓÃ SetParameter
            if (element is IParameterPage mainFramePage)
            {
                mainFramePage.SetParameter(parameter);
            }

            RootGrid.Children.Add(element);
        }
        else
        {
            if (RootGrid.Children.Count > 1)
            {
                // ½« targetElement ÒÆ¶¯µ½×îºó
                RootGrid.Children.Move(Convert.ToUInt32(RootGrid.Children.IndexOf(targetElement)), Convert.ToUInt32(RootGrid.Children.Count - 1));
            }
        }

        // Î¬»¤Âß¼­·µ»ØÕ»£ºÄ¿±êÒ³¿ÉÄÜÀ´×ÔÕ»ÖĞ£¬Ò²¿ÉÄÜÊÇ·µ»ØÊ±±£ÁôÏÂÀ´µÄÒ³Ãæ.
        _backStack.Remove(targetElement);
        _backStack.Add(targetElement);

        // Í·Ïñ´®Áªµ¼º½±ØĞëÒÖÖÆµş²ãÒ³×ÔÉíµÄµ­Èë£¬±ÜÃâÁ½Ì×¹ı¶ÉÍ¬Ê±²¥·Å£»
        // Ö®ºóÒÔÄ¬ÈÏ²ÎÊı·µ»ØÍ¬Ò»Ò³ÃæÊ±ÔÙ»Ö¸´µ­Èë¡£
        Implicit.SetShowAnimations(targetElement, animateIn ? showSet : instantSet);
        Implicit.SetHideAnimations(targetElement, hideSet);

        // ÉèÖÃ¿É¼ûĞÔ
        foreach (var child in _backStack)
        {
            child.Visibility = child == targetElement ? Visibility.Visible : Visibility.Collapsed;
            if (child != targetElement && child is ICancelPageViewModel cancelPageViewModel)
            {
                cancelPageViewModel.CancelLoading();
            }
        }

        CurrentContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public object? GetCurrentContent()
    {
        if (_backStack.Count > 0)
        {
            return _backStack[^1];
        }

        return default;
    }
}
