// Copyright (c) Richasy. All rights reserved.

using System.Collections.Concurrent;
using Microsoft.Extensions.ObjectPool;
using Microsoft.UI;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;
using Vortice.Direct2D1;
using Vortice.DirectWrite;

namespace Richasy.Danmaku;

/// <summary>
/// 对象池管理器，使用 Microsoft.Extensions.ObjectPool.
/// </summary>
internal sealed class ObjectPoolManager : IDisposable
{
    private sealed class BorrowScope(ObjectPoolManager pool) : IDisposable
    {
        private bool ended;

        public void Dispose()
        {
            lock (pool.lifetime)
            {
                pool.VerifyOwner();
                if (!ended)
                {
                    ended = true;
                    pool.borrowers--;
                    pool.Drain();
                }
            }
        }
    }

    /// <summary>
    /// 纹理缓存条目.
    /// </summary>
    private sealed class TexturePoolEntry
    {
        public ID2D1Bitmap1 Bitmap;

        public float Width;

        public float Height;

        public int RefCount;
    }

    /// <summary>
    /// DanmakuItem 对象池策略.
    /// </summary>
    private sealed class DanmakuItemPoolPolicy : IPooledObjectPolicy<DanmakuItem>
    {
        public DanmakuItem Create()
        {
            return new DanmakuItem();
        }

        public bool Return(DanmakuItem obj)
        {
            if (obj == null)
            {
                return false;
            }

            obj.Id = null;
            obj.StartMs = 0u;
            obj.HasBorder = false;
            obj.HasOutline = true;
            obj.AllowDensityControl = true;
            obj.IsRealtime = false;
            obj.BaseFontSize = 0f;
            obj.OutlineSize = 2f;
            obj.FontFamilyName = null;
            obj.Text = null;
            obj.IsBold = null;
            obj.Mode = DanmakuMode.Rolling;
            obj.TextColor = Colors.White;
            obj.OutlineColor = Colors.Black;
            obj.StartX = 0f;
            obj.StartY = 0f;
            obj.EndX = 0f;
            obj.EndY = 0f;
            obj.MarginLeft = 0;
            obj.MarginRight = 0;
            obj.MarginBottom = 0;
            obj.AlignmentMode = DanmakuAlignmentMode.Default;
            obj.AnchorMode = DanmakuAlignmentMode.UpperLeft;
            obj.StartAlpha = 0;
            obj.EndAlpha = 0;
            obj.DurationMs = 0uL;
            obj.TranslationDurationMs = 0uL;
            obj.TranslationDelayMs = 0uL;
            obj.AlphaDurationMs = 0uL;
            obj.AlphaDelayMs = 0uL;
            obj.RotateZ = 0f;
            obj.RotateY = 0f;
            obj.KeepDefinedFontSize = false;
            return true;
        }
    }

    /// <summary>
    /// RenderItem 对象池策略.
    /// </summary>
    private sealed class RenderItemPoolPolicy : IPooledObjectPolicy<DanmakuDirectXRenderItem>
    {
        public DanmakuDirectXRenderItem Create()
        {
            return new DanmakuDirectXRenderItem();
        }

        public bool Return(DanmakuDirectXRenderItem obj)
        {
            if (obj == null)
            {
                return false;
            }

            obj.TextLayout?.Dispose();
            obj.TextLayout = null;
            obj.TextFormat = null;
            obj.Item = null;
            return true;
        }
    }

    private bool _isDisposed;
    private readonly object lifetime = new object();
    private int ownerThread;
    private int borrowers;
    private bool closing;
    private Exception releaseError;
    private readonly Queue<Action> deferred = new Queue<Action>();
    private readonly ObjectPool<DanmakuItem> _danmakuItemPool;
    private readonly ObjectPool<DanmakuDirectXRenderItem> _renderItemPool;
    private readonly ConcurrentDictionary<TextureCacheKey, TexturePoolEntry> _textureCache;
    private readonly ConcurrentDictionary<TextureCacheKey, IDWriteTextLayout> _textLayoutCache;

    internal void BindOwner()
    {
        ownerThread = Environment.CurrentManagedThreadId;
    }

    private void VerifyOwner()
    {
        if (ownerThread != 0 && ownerThread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Pool access outside resource owner");
        }

        if (releaseError != null)
        {
            throw new InvalidOperationException("Pool release failed", releaseError);
        }
    }

    internal IDisposable Borrow()
    {
        lock (lifetime)
        {
            VerifyOwner();
            ObjectDisposedException.ThrowIf(closing, this);
            borrowers++;
            return new BorrowScope(this);
        }
    }

    private void Release(Action release)
    {
        lock (lifetime)
        {
            VerifyOwner();
            deferred.Enqueue(release);
            Drain();
        }
    }

    private void Drain()
    {
        if (borrowers != 0 || releaseError != null)
        {
            return;
        }

        while (deferred.TryPeek(out var release))
        {
            try
            {
                release();
                deferred.Dequeue();
            }
            catch (Exception ex)
            {
                releaseError = ex;
                throw;
            }
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ObjectPoolManager"/> class.
    /// </summary>
    public ObjectPoolManager()
    {
        var danmakuItemPoolProvider = new DefaultObjectPoolProvider
        {
            MaximumRetained = 2000,
        };
        _danmakuItemPool = danmakuItemPoolProvider.Create(new DanmakuItemPoolPolicy());
        var renderItemPoolProvider = new DefaultObjectPoolProvider
        {
            MaximumRetained = 2000,
        };
        _renderItemPool = renderItemPoolProvider.Create(new RenderItemPoolPolicy());
        _textureCache = new ConcurrentDictionary<TextureCacheKey, TexturePoolEntry>();
        _textLayoutCache = new ConcurrentDictionary<TextureCacheKey, IDWriteTextLayout>();
    }

    /// <summary>
    /// 从对象池获取 DanmakuItem.
    /// </summary>
    public DanmakuItem RentDanmakuItem()
    {
        return _danmakuItemPool.Get();
    }

    /// <summary>
    /// 归还 DanmakuItem 到对象池.
    /// </summary>
    public void ReturnDanmakuItem(DanmakuItem item)
    {
        if (item != null)
        {
            _danmakuItemPool.Return(item);
        }
    }

    /// <summary>
    /// 从对象池获取 DanmakuDirectXRenderItem.
    /// </summary>
    public DanmakuDirectXRenderItem RentRenderItem(DanmakuItem item)
    {
        lock (lifetime)
        {
            VerifyOwner();
            ObjectDisposedException.ThrowIf(closing, this);
            var renderItem = _renderItemPool.Get();
            renderItem.ReturnRequested = false;
            renderItem.Initialize(item);
            return renderItem;
        }
    }

    /// <summary>
    /// 归还 DanmakuDirectXRenderItem 到对象池.
    /// </summary>
    public void ReturnRenderItem(DanmakuDirectXRenderItem item)
    {
        Return(item, clearTexture: false);
    }

    /// <summary>
    /// 归还 DanmakuDirectXRenderItem 到对象池，并清理对应的纹理缓存.
    /// </summary>
    /// <param name="item">要归还的渲染项.</param>
    public void ReturnRenderItemAndClearTexture(DanmakuDirectXRenderItem item)
    {
        Return(item, clearTexture: true);
    }

    private void Return(DanmakuDirectXRenderItem item, bool clearTexture)
    {
        lock (lifetime)
        {
            VerifyOwner();
            if (item == null || item.ReturnRequested)
            {
                return;
            }

            item.ReturnRequested = true;
            Release(() =>
            {
                if (clearTexture && item.Item != null)
                {
                    ReleaseTexture(new TextureCacheKey(item.Item.Text, item.Item.TextColor, item.Item.OutlineColor, item.FontSize, item.Item.HasOutline));
                }

                _renderItemPool.Return(item);
            });
        }
    }

    /// <summary>
    /// 存储纹理到缓存（无引用计数模式）.
    /// </summary>
    public void PreRenderTexture(TextureCacheKey key, ID2D1Bitmap1 bitmap, float width, float height, IDWriteTextLayout textLayout)
    {
        VerifyOwner();
        ObjectDisposedException.ThrowIf(closing, this);
        if (_textureCache.ContainsKey(key))
        {
            bitmap.Dispose();
            return;
        }

        _textureCache.TryAdd(key, new TexturePoolEntry
        {
            Bitmap = bitmap,
            Width = width,
            Height = height,
            RefCount = 0,
        });
    }

    /// <summary>
    /// 从缓存获取纹理（简化版：无引用计数）.
    /// </summary>
    public bool TryGetTexture(TextureCacheKey key, out ID2D1Bitmap1 bitmap, out float width, out float height)
    {
        VerifyOwner();
        ObjectDisposedException.ThrowIf(closing, this);
        if (_textureCache.TryGetValue(key, out var value) && value.Bitmap != null)
        {
            bitmap = value.Bitmap;
            width = value.Width;
            height = value.Height;
            return true;
        }

        bitmap = null;
        width = 0f;
        height = 0f;
        return false;
    }

    /// <summary>
    /// 从缓存获取 TextLayout（无锁，高性能）.
    /// </summary>
    public bool TryGetTextLayout(TextureCacheKey key, out IDWriteTextLayout textLayout)
    {
        return _textLayoutCache.TryGetValue(key, out textLayout);
    }

    /// <summary>
    /// 标记纹理为未使用状态，并立即释放资源（无缓存模式）.
    /// </summary>
    public void MarkTextureUnused(TextureCacheKey key)
    {
        Release(() =>
        {
            ReleaseTexture(key);
        });
    }

    internal void ClearTextures()
    {
        Release(() =>
        {
            foreach (var key in _textureCache.Keys)
            {
                ReleaseTexture(key);
            }
        });
    }

    private void ReleaseTexture(TextureCacheKey key)
    {
        if (_textureCache.TryGetValue(key, out var value))
        {
            value.Bitmap?.Dispose();
            value.Bitmap = null;
            _textureCache.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// 获取纹理缓存统计信息.
    /// </summary>
    public (int Total, int InUse) GetTextureStats()
    {
        var count = _textureCache.Count;
        var inUse = _textureCache.Values.Count(e => e.RefCount > 0);
        return (Total: count, InUse: inUse);
    }

    /// <summary>
    /// 获取对象池统计信息（注意：ObjectPool 不提供 Count）.
    /// </summary>
    public (int TextureCache, int TextLayoutCache) GetPoolStats()
    {
        return (TextureCache: _textureCache.Count, TextLayoutCache: _textLayoutCache.Count);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (lifetime)
        {
            VerifyOwner();
            if (!closing)
            {
                closing = true;
                Release(DisposeCore);
            }
        }
    }

    private void DisposeCore()
    {
        if (_isDisposed)
        {
            return;
        }

        foreach (var value in _textureCache.Values)
        {
            value.Bitmap?.Dispose();
        }

        _textureCache.Clear();
        foreach (var value2 in _textLayoutCache.Values)
        {
            value2?.Dispose();
        }

        _textLayoutCache.Clear();
        _isDisposed = true;
    }
}
