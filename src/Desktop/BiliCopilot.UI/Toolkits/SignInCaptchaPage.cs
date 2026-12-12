// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;

namespace BiliCopilot.UI.Toolkits;

internal static class SignInCaptchaPage
{
    internal static string Create(string siteKey, string challenge, string key, bool darkMode)
        => $$"""
            <!doctype html>
            <html lang="zh-Hans">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <meta name="color-scheme" content="{{(darkMode ? "dark" : "light")}}">
              <meta http-equiv="Content-Security-Policy"
                    content="default-src 'none'; script-src 'nonce-{{key}}' https://*.geetest.com; style-src 'unsafe-inline' https://*.geetest.com; img-src data: https://*.geetest.com; connect-src https://*.geetest.com; frame-src https://*.geetest.com">
              <style>
                :root, body { margin: 0; background: transparent; }
                .geetest_fullpage_ghost, .geetest_panel_ghost, .geetest_popup_ghost {
                  opacity: 0 !important;
                }
                .geetest_wind.geetest_fullpage_click .geetest_fullpage_click_box,
                .geetest_holder.geetest_silver .geetest_widget,
                .geetest_holder.geetest_silver.geetest_popup .geetest_popup_box {
                  background: transparent !important;
                  border-color: transparent !important;
                  box-shadow: none !important;
                }
                [data-native-action], [data-native-only] { display: none !important; }
              </style>
            </head>
            <body>
              <script nonce="{{key}}">
                const key = "{{JsonEncodedText.Encode(key)}}";
                const fail = () => chrome.webview.postMessage({ key, failed: true });
                const close = () => chrome.webview.postMessage({ key, closed: true });
                const startupTimeout = setTimeout(fail, 15000);
                let buttons = {};
                let lastActions;
                const canClick = button => button && !button.classList.contains("geetest_disable")
                  && !button.disabled && button.getAttribute("aria-disabled") !== "true";
                const syncActions = () => {
                  const toolbar = [...document.querySelectorAll(".geetest_holder.geetest_silver .geetest_panel")]
                    .find(panel => panel.closest(".geetest_silver").getClientRects().length);
                  const confirm = toolbar?.querySelector(".geetest_commit");
                  const refresh = toolbar?.querySelector(".geetest_refresh");
                  buttons = { confirm, refresh };
                  confirm?.setAttribute("data-native-action", "");
                  refresh?.setAttribute("data-native-action", "");
                  const compact = Boolean((confirm || refresh) && ![...toolbar.querySelectorAll(
                    "a.geetest_close, a.geetest_feedback, a.geetest_voice"
                  )].some(button => getComputedStyle(button).display !== "none"));
                  toolbar?.toggleAttribute("data-native-only", compact);
                  const picture = toolbar?.closest(".geetest_silver")?.querySelector(".geetest_table_box");
                  const actions = {
                    confirm: Boolean(confirm),
                    refresh: Boolean(refresh),
                    canConfirm: Boolean(canClick(confirm)),
                    visibleHeight: compact && picture ? Math.ceil(picture.getBoundingClientRect().bottom) + 4 : null
                  };
                  const state = JSON.stringify(actions);
                  if (lastActions !== state) {
                    lastActions = state;
                    chrome.webview.postMessage({ key, actions });
                  }
                };
                chrome.webview.addEventListener("message", ({ data }) => {
                  if (data !== "confirm" && data !== "refresh") return;
                  const button = buttons[data];
                  if (canClick(button)) button.click();
                });
                const script = document.createElement("script");
                script.src = "https://static.geetest.com/static/tools/gt.js";
                script.onerror = fail;
                script.onload = () => {
                  try {
                    initGeetest({
                      gt: "{{JsonEncodedText.Encode(siteKey)}}",
                      challenge: "{{JsonEncodedText.Encode(challenge)}}",
                      offline: false,
                      new_captcha: true,
                      product: "bind",
                      next_width: "260px",
                      bg_color: "transparent",
                      hideClose: true,
                      hideSuccess: true,
                      timeout: 15000,
                      https: true
                    }, captcha => {
                      captcha.onError(fail);
                      captcha.onClose(close);
                      captcha.onSuccess(() => {
                        const result = captcha.getValidate();
                        chrome.webview.postMessage({
                          key,
                          challenge: result.geetest_challenge,
                          validate: result.geetest_validate,
                          seccode: result.geetest_seccode
                        });
                      });
                      captcha.onReady(() => {
                        clearTimeout(startupTimeout);
                        new MutationObserver(syncActions).observe(document.body, {
                          subtree: true, childList: true, attributes: true,
                          attributeFilter: ["class", "aria-disabled", "disabled", "style", "hidden"]
                        });
                        document.addEventListener("keydown", event => {
                          if (event.key === "Escape") {
                            close();
                          }
                        });
                        chrome.webview.postMessage({ key, ready: true });
                        try {
                          captcha.verify();
                        } catch {
                          fail();
                        }
                      });
                    });
                  } catch {
                    fail();
                  }
                };
                document.head.append(script);
              </script>
            </body>
            </html>
            """;
}
