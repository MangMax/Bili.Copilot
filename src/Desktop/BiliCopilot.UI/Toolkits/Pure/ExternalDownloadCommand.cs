// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using System.Diagnostics;

namespace BiliCopilot.UI.Toolkits;

internal static class ExternalDownloadCommand
{
    internal static string CopyText(DownloadRequest request, string? quality)
        => "BBDown " + string.Join(" ", PublicArguments(request, quality)
            .Select(value => value.StartsWith('-') ? value : $"\"{value}\""));

    internal static ProcessStartInfo StartInfo(DownloadRequest request, string? quality)
    {
        var start = new ProcessStartInfo("BBDown");
        if (!string.IsNullOrEmpty(request.Cookie))
        {
            start.ArgumentList.Add("--cookie");
            start.ArgumentList.Add(request.Cookie);
        }

        if (!string.IsNullOrEmpty(request.AccessToken))
        {
            start.ArgumentList.Add("-token");
            start.ArgumentList.Add(request.AccessToken);
        }

        foreach (var argument in PublicArguments(request, quality))
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static List<string> PublicArguments(DownloadRequest request, string? quality)
    {
        var args = new List<string> { "-e", request.Encoding!, "--work-dir", request.OutputDirectory, "-ua", request.UserAgent };
        if (quality is not null)
        {
            args.Add("-q");
            args.Add(quality);
        }

        if (request.Pages is not null)
        {
            args.Add("--select-page");
            args.Add(request.Pages);
        }

        switch (request.Kind)
        {
            case DownloadKind.Cover:
                args.Add("--cover-only");
                break;
            case DownloadKind.Danmaku:
                args.Add("--danmaku-only");
                break;
            case DownloadKind.Audio:
                args.Add("--audio-only");
                break;
            case DownloadKind.Subtitles:
                args.Add("--sub-only");
                if (!request.SkipAiSubtitles)
                {
                    args.Add("--skip-ai");
                    args.Add("False");
                }

                break;
        }

        if (request.IncludeDanmaku)
        {
            args.Add("-dd");
        }

        args.Add(request.Url);
        return args;
    }
}
