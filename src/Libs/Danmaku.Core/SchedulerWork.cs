// Copyright (c) Richasy. All rights reserved.

using System.Threading.Tasks;

namespace Richasy.Danmaku;

internal sealed class SchedulerWork
{
    internal readonly long Instance;

    internal readonly long AdmissionScene;

    internal long Scene;

    internal readonly uint Target;

    internal bool Seek;

    internal readonly TaskCompletionSource<SchedulerOutcome> Completion = new TaskCompletionSource<SchedulerOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

    internal SchedulerSelection Selection { get; set; }

    internal SchedulerWork(long instance, long admissionScene, long scene, uint target, bool seek)
    {
        Instance = instance;
        AdmissionScene = admissionScene;
        Scene = scene;
        Target = target;
        Seek = seek;
    }
}
