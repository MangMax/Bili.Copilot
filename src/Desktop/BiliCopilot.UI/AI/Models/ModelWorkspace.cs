// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliCopilot.UI.Services.AI;

internal sealed record ModelDocument(ModelState State, Dictionary<Guid, string> Keys)
{
    internal static ModelDocument Empty => new(new([], []), []);
}

[JsonSerializable(typeof(ModelDocument))]
internal sealed partial class ModelJson : JsonSerializerContext;

internal interface IModelStore
{
    Task<ModelDocument> ReadAsync(CancellationToken cancellationToken);

    Task WriteAsync(ModelDocument document, CancellationToken cancellationToken);
}

/// <summary>One workspace per Bili account. Never put credentials into a control, route or log.</summary>
public sealed class ModelWorkspace : IDisposable
{
    private readonly IModelStore _store;
    private readonly ModelCatalogClient _catalog;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _lifecycle = new();
    private int _operations;
    private bool _disposed;
    private long _revision;
    private long _textRevision;

    internal ModelWorkspace(IModelStore store, ModelCatalogClient catalog)
    {
        _store = store;
        _catalog = catalog;
        Lifetime = _lifetime.Token;
    }

    internal CancellationToken Lifetime { get; }

    public async Task<ModelState> LoadAsync(CancellationToken cancellationToken = default)
        => (await ReadAsync(cancellationToken).ConfigureAwait(false)).Document.State;

    public async Task<ModelState> SaveAsync(
        Guid? id, string name, ModelProtocol protocol, string endpoint, string? key, bool discover,
        CancellationToken cancellationToken = default, string? iconData = null)
    {
        var root = ModelEndpoints.Normalize(protocol, endpoint);
        var (doc, revision) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var old = id is Guid source ? Find(doc, source) : null;
        if (old != null && (old.Protocol != protocol || old.Endpoint != root.AbsoluteUri))
        {
            throw new InvalidOperationException("服务地址或协议变化时请新建连接，避免误用原密钥。");
        }

        var target = id ?? Guid.NewGuid();
        var secret = string.IsNullOrWhiteSpace(key) ? doc.Keys.GetValueOrDefault(target, string.Empty) : key.Trim();
        ValidateKey(secret);

        var next = new ModelConnection(target, name.Trim(), protocol, root.AbsoluteUri, secret.Length != 0,
            old?.UpdatedAt, old?.Catalog ?? [], old?.Overrides ?? [])
        {
            IconData = iconData switch
            {
                null => old?.IconData,
                "" => null,
                _ when ModelIcon.ReadPng(iconData) is not null => iconData,
                _ => throw new InvalidOperationException("图标无效，请重新选择图片。"),
            },
        };
        ValidateName(doc, next);
        if (discover)
        {
            var models = await QueryAsync(token => _catalog.DiscoverAsync(protocol, root, secret, token), cancellationToken).ConfigureAwait(false);
            if (models.Count == 0)
            {
                throw new InvalidOperationException("服务没有返回模型，原目录未改动。可仅保存连接，再手动添加模型。");
            }

            next = next with { Catalog = models, UpdatedAt = DateTimeOffset.UtcNow };
        }
        else if (old != null && secret != doc.Keys.GetValueOrDefault(target, string.Empty))
        {
            next = next with { UpdatedAt = null };
        }

        return await UpdateAsync(current => Save(current, next, secret), revision, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ModelState> RefreshAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (doc, revision) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var connection = Find(doc, id);
        var key = doc.Keys.GetValueOrDefault(id, string.Empty);
        var models = await QueryAsync(token => _catalog.DiscoverAsync(connection.Protocol,
            ModelEndpoints.Normalize(connection.Protocol, connection.Endpoint), key, token), cancellationToken).ConfigureAwait(false);
        if (models.Count == 0)
        {
            throw new InvalidOperationException("目录为空，已保留原列表。");
        }

        return await UpdateAsync(current => Save(current, connection with { Catalog = models, UpdatedAt = DateTimeOffset.UtcNow }, key),
            revision, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ModelState> EnrichAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (doc, revision) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var connection = Find(doc, id);
        if (!ModelEndpoints.CanEnrich(connection) || connection.Catalog.Count == 0)
        {
            throw new InvalidOperationException("请先从支持匹配的官方地址读取模型。");
        }

        var provider = connection.Protocol == ModelProtocol.Gemini ? "google" : connection.Protocol.ToString().ToLowerInvariant();
        var matches = await QueryAsync(token => _catalog.CompareAsync(provider, connection.Catalog, token), cancellationToken).ConfigureAwait(false);
        if (!matches.Any(m => m.Reference != null))
        {
            throw new InvalidOperationException("没有精确匹配的模型，原有声明已保留。");
        }

        return await UpdateAsync(current => Save(current, connection with { Catalog = matches.Select(m => m.Effective).ToArray() },
            current.Keys.GetValueOrDefault(id, string.Empty)), revision, cancellationToken).ConfigureAwait(false);
    }

    public Task<ModelState> RemoveAsync(Guid id) => UpdateAsync(doc =>
    {
        var connection = Find(doc, id);
        doc.Keys.Remove(id);
        var choices = doc.State.Defaults.Where(x => x.Value.ConnectionId != id).ToDictionary();
        return doc with { State = new(doc.State.Connections.Where(x => x != connection).ToArray(), choices) };
    });

    public Task<ModelState> SetDefaultAsync(ModelRole role, Guid? id, string? modelId, string? effort = null)
        => UpdateAsync(doc =>
        {
            if (id is Guid selected)
            {
                var connection = Find(doc, selected);
                var descriptor = connection.Models.FirstOrDefault(m => m.Id == modelId);
                if (descriptor == null || !ModelEndpoints.CanSetDefault(descriptor, role))
                {
                    throw new InvalidOperationException("请先核实并标注此用途需要的输入与输出能力。");
                }

                var level = role == ModelRole.Text ? effort : null;
                ReasoningOptions.Validate(connection, descriptor, level);
                doc.State.Defaults[role] = new(selected, descriptor.Id) { Effort = level };
            }
            else
            {
                doc.State.Defaults.Remove(role);
            }

            return doc;
        });

    public Task<ModelState> SetModelAsync(Guid id, ModelDescriptor model)
        => UpdateAsync(doc =>
        {
            if (string.IsNullOrWhiteSpace(model.Id) || model.Id.Any(char.IsControl) || model.Id.Length > 512 || model.Context <= 0)
            {
                throw new InvalidOperationException("请检查模型 ID 和上下文长度。");
            }

            var item = Find(doc, id);
            var modelId = model.Id.Trim();
            var replacement = model with
            {
                Id = modelId,
                Supported = model.Supported & model.Known,
                Conflicts = ModelAbility.None,
                Supplemented = ModelAbility.None,
                CatalogBound = item.Catalog.Any(m => m.Id == modelId),
            };
            return Save(doc, item with { Overrides = item.Overrides.Where(m => m.Id != replacement.Id).Prepend(replacement).ToArray() },
                doc.Keys.GetValueOrDefault(id, string.Empty));
        });

    public Task<ModelState> ResetModelAsync(Guid id, string modelId)
        => UpdateAsync(doc =>
        {
            var item = Find(doc, id);
            var reset = item with { Overrides = item.Overrides.Where(m => m.Id != modelId).ToArray() };
            if (!reset.Models.Any(m => m.Id == modelId))
            {
                foreach (var pair in doc.State.Defaults.Where(x => x.Value.ConnectionId == id && x.Value.ModelId == modelId).ToArray())
                {
                    doc.State.Defaults.Remove(pair.Key);
                }
            }

            return Save(doc, reset, doc.Keys.GetValueOrDefault(id, string.Empty));
        });

    internal async Task<(VideoTaskRoute Route, ModelConnection Connection, string Key)?> ResolveAsync(CancellationToken cancellationToken, ModelChoice? localChoice = null)
    {
        var (doc, revision) = await WithStoreAsync(async ct => (await _store.ReadAsync(ct).ConfigureAwait(false), localChoice is null ? _textRevision : _revision), cancellationToken).ConfigureAwait(false);
        var choice = localChoice ?? doc.State.Defaults.GetValueOrDefault(ModelRole.Text);
        if (choice is null)
        {
            return null;
        }

        var item = doc.State.Connections.FirstOrDefault(c => c.Id == choice.ConnectionId);
        var model = item?.Models.FirstOrDefault(m => m.Id == choice.ModelId);
        if (item == null || model == null || !ModelEndpoints.CanSetDefault(model, ModelRole.Text))
        {
            return null;
        }

        if (!item.HasKey && ModelEndpoints.NeedsInferenceKey(item))
        {
            throw new InvalidOperationException("此连接只有模型目录，运行任务前请在设置里补充服务密钥。");
        }

        ReasoningOptions.Validate(item, model, choice.Effort);
        var useTools = (model.Supported & ~model.Conflicts & ~model.Supplemented & ModelAbility.Tools) != 0;
        return (new(item.Id, item.Name, model.Id, item.Endpoint, useTools, revision) { Effort = choice.Effort, LocalChoice = localChoice }, item, doc.Keys.GetValueOrDefault(item.Id, string.Empty));
    }

    internal bool IsCurrent(VideoTaskRoute route)
        => !Lifetime.IsCancellationRequested && (route.LocalChoice is null ? Interlocked.Read(ref _textRevision) : Interlocked.Read(ref _revision)) == route.Revision;

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_operations == 0)
            {
                _lock.Dispose();
            }
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    // Account teardown may race a pending encrypted write. Never dispose a semaphore with active waiters.
    private async Task<T> WithStoreAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken token)
    {
        lock (_lifecycle)
        {
            if (_disposed)
            {
                throw new OperationCanceledException(Lifetime);
            }

            _operations++;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
            await _lock.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                return await operation(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                _lock.Release();
            }
        }
        finally
        {
            lock (_lifecycle)
            {
                if (--_operations == 0 && _disposed)
                {
                    _lock.Dispose();
                }
            }
        }
    }

    private static void ValidateKey(string key)
    {
        if (key.Any(c => c is < '!' or > '~'))
        {
            throw new InvalidOperationException("请检查密钥是否含有空格、换行或无效字符。");
        }
    }

    private static ModelConnection Find(ModelDocument doc, Guid id)
        => doc.State.Connections.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("该连接已被移除。");

    private static void ValidateName(ModelDocument doc, ModelConnection next)
    {
        if (string.IsNullOrWhiteSpace(next.Name) || next.Name.Any(char.IsControl)
            || doc.State.Connections.Any(c => c.Id != next.Id && c.Name.Equals(next.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("请为连接填写一个未使用的名称。");
        }
    }

    private static ModelDocument Save(ModelDocument doc, ModelConnection next, string key)
    {
        ValidateName(doc, next);
        if (key.Length > 0)
        {
            doc.Keys[next.Id] = key;
        }

        var items = doc.State.Connections.ToList();
        var index = items.FindIndex(c => c.Id == next.Id);
        if (index >= 0)
        {
            items[index] = next;
        }
        else
        {
            items.Add(next);
        }

        return doc with { State = doc.State with { Connections = items } };
    }

    private Task<(ModelDocument Document, long Revision)> ReadAsync(CancellationToken token)
        => WithStoreAsync(async ct => (await _store.ReadAsync(ct).ConfigureAwait(false), _revision), token);

    // Changes to unrelated defaults (e.g. image output) must not revoke an approved text task.
    private static (ModelChoice? Choice, string? Name, ModelDescriptor? Model, string? Key) TextSelection(ModelDocument document)
    {
        if (!document.State.Defaults.TryGetValue(ModelRole.Text, out var choice))
        {
            return default;
        }

        var connection = Find(document, choice.ConnectionId);
        return (choice, connection.Name, connection.Models.FirstOrDefault(m => m.Id == choice.ModelId), document.Keys.GetValueOrDefault(connection.Id));
    }

    private Task<ModelState> UpdateAsync(Func<ModelDocument, ModelDocument> update, long? expected = null, CancellationToken token = default)
        => WithStoreAsync(async ct =>
        {
            if (expected.HasValue && expected != _revision)
            {
                throw new InvalidOperationException("模型设置已更改，请刷新后重试。");
            }

            var current = await _store.ReadAsync(ct).ConfigureAwait(false);
            var previous = TextSelection(current);
            var next = update(current);
            await _store.WriteAsync(next, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _revision);
            if (TextSelection(next) != previous)
            {
                Interlocked.Increment(ref _textRevision);
            }

            return next.State;
        }, token);

    private async Task<T> QueryAsync<T>(Func<CancellationToken, Task<T>> query, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
        linked.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            return await query(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !Lifetime.IsCancellationRequested)
        {
            throw new InvalidOperationException("目录请求超时，原有设置保持不变。");
        }
        catch (ModelCatalogHttpException ex)
        {
            var message = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "服务拒绝访问，请检查密钥与权限。",
                HttpStatusCode.TooManyRequests => ex.RetryAfter is TimeSpan delay ? $"请求过多，请在 {Math.Ceiling(delay.TotalSeconds)} 秒后重试。" : "请求过多，请稍后再试。",
                HttpStatusCode.NotFound => "此地址没有模型列表，请检查接口根地址或手动添加。",
                _ => ex.Message,
            };
            throw new InvalidOperationException(message);
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException or JsonException or InvalidDataException or ArgumentException)
        {
            throw new InvalidOperationException("无法读取模型目录，请检查服务地址、密钥和网络。原有设置保持不变。");
        }
    }
}
