// Copyright (c) Richasy. All rights reserved.

namespace Richasy.Danmaku;

internal readonly record struct CoreSurfaceSize(float Width, float Height, float Scale)
{
    internal bool Positive
    {
        get
        {
            if (float.IsFinite(Width) && float.IsFinite(Height) && float.IsFinite(Scale) && Width > 0f && Height > 0f)
            {
                return Scale > 0f;
            }

            return false;
        }
    }
}
