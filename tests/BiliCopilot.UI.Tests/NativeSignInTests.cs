// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.Security.Cryptography;
using System.Text.Json;
using static BiliCopilot.UI.Toolkits.NativeSignInClient;

namespace BiliCopilot.UI.Tests;

public sealed class NativeSignInTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaptchaPageKeepsChallengeDataInsideScriptStrings(bool dark)
    {
        const string challenge = "验证\"\\\n</script><script>";
        var html = SignInCaptchaPage.Create("site", challenge, "nonce", dark);
        Assert.Contains("const key = \"nonce\";", html);
        Assert.Contains("gt: \"site\",", html);
        Assert.DoesNotContain("</script><script>", html);
        var line = html.Split('\n').Select(s => s.Trim()).First(s => s.StartsWith("challenge: \"", StringComparison.Ordinal));
        using var value = JsonDocument.Parse(line["challenge: ".Length..^1]);
        Assert.Equal(challenge, value.RootElement.GetString());
    }

    [Fact]
    public async Task SmsFlowAcceptsTheKeyReturnedAfterVerification()
    {
        using var server = new Passport();
        using var client = new NativeSignInClient(handler: server);
        var challenge = await client.GetCaptchaAsync(default);
        var key = await client.SendCodeAsync("86", "test", challenge, new("challenge", "proof", "code"), default);
        Assert.Equal("sms-key", key);
        var result = await client.SignInWithSmsAsync("86", "test", "000000", key, default);
        Assert.Equal(42, result.Token.UserId);
    }

    [Fact]
    public async Task PasswordLoginSurfacesTheChallengeBeforeContinuing()
    {
        using var server = new Passport();
        using var client = new NativeSignInClient(handler: server);
        var error = await Assert.ThrowsAsync<SignInException>(() => client.SignInWithPasswordAsync("test", "sample", null, null, default));
        Assert.Equal(new CaptchaChallenge("token", "site", "challenge"), error.Captcha);
        var result = await client.SignInWithPasswordAsync("test", "sample", error.Captcha, new("challenge", "proof", "code"), default);
        Assert.Equal(42, result.Token.UserId);
    }

    private sealed class Passport : HttpMessageHandler
    {
        private const string Login = """{"code":0,"data":{"token_info":{"mid":42,"access_token":"sample","refresh_token":"sample","expires_in":60},"cookie_info":{"cookies":[{"name":"SESSDATA","value":"sample"}]}}}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var form = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            using var rsa = RSA.Create(2048);
            var response = request.RequestUri!.AbsolutePath switch
            {
                "/x/passport-login/web/key" => JsonSerializer.Serialize(new { code = 0, data = new { hash = "salt", key = rsa.ExportSubjectPublicKeyInfoPem() } }),
                "/x/passport-login/captcha" => """{"code":0,"data":{"type":"geetest","token":"token","geetest":{"gt":"site","challenge":"challenge"}}}""",
                "/x/passport-login/sms/send" when form.Contains("gee_validate=proof") => """{"code":0,"data":{"captcha_key":"sms-key"}}""",
                "/x/passport-login/login/sms" when form.Contains("captcha_key=sms-key") => Login,
                "/x/passport-login/oauth2/login" when form.Contains("gee_validate=proof") => Login,
                "/x/passport-login/oauth2/login" => """{"code":-105,"data":{"url":"https://passport.bilibili.com/?recaptcha_token=token&gee_gt=site&gee_challenge=challenge"}}""",
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath),
            };
            return new HttpResponseMessage { Content = new StringContent(response) };
        }
    }
}
