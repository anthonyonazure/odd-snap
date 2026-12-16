using System.Net.Http;

namespace OddSnap.Services.Destinations;

/// <summary>Everything an adapter may use for one connection: its settings, its secrets and, for browser sign-in, its access token.</summary>
public sealed class DestinationContext
{
    public required DestinationConnection Connection { get; init; }

    /// <summary>A secret field's value by key, or empty.</summary>
    public required Func<string, string> Secret { get; init; }

    /// <summary>A fresh access token, for browser-signed-in kinds; throws when signed out.</summary>
    public Func<CancellationToken, Task<string>>? AccessToken { get; init; }

    public HttpClient Http { get; init; } = DestinationHttp.Client;

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>Things an adapter wants said beside the result (a link limited to an organisation, for example).</summary>
    public List<string> Notes { get; } = [];

    public string Value(string key) => Connection.Get(key).Trim();

    /// <summary>A required non-secret value, or a plain-words error naming the field.</summary>
    public string Required(string key, string label)
    {
        var value = Value(key);
        return value.Length > 0 ? value : throw new DestinationException($"Fill in {label} for {Connection.DisplayName}.");
    }

    /// <summary>A required secret, or a plain-words error naming the field.</summary>
    public string RequiredSecret(string key, string label)
    {
        var value = Secret(key).Trim();
        return value.Length > 0 ? value : throw new DestinationException($"Fill in {label} for {Connection.DisplayName}.");
    }

    public async Task<string> TokenAsync(CancellationToken cancellation) =>
        AccessToken is null ? throw new DestinationException("This destination has no sign-in.") : await AccessToken(cancellation).ConfigureAwait(false);
}

/// <summary>
/// One kind of storage. Adding a kind means one adapter like this and one entry in
/// <see cref="DestinationCatalog"/>; uploading, retries, links, progress and the settings
/// screens come from the shared layer.
/// </summary>
public interface IDestinationAdapter
{
    /// <summary>Puts the file at <see cref="DestinationFile.RemotePath"/> (or beside it under a new name, never over another file).</summary>
    Task<DestinationStored> UploadAsync(DestinationContext context, DestinationFile file, IProgress<double>? progress, CancellationToken cancellation);

    /// <summary>The link for <paramref name="mode"/>, or null when the store can't give one that way (the caller explains).</summary>
    Task<string?> LinkAsync(DestinationContext context, DestinationStored stored, DestinationLinkMode mode, CancellationToken cancellation);

    /// <summary>Removes an uploaded file: used only to clean up the small file "Test" writes.</summary>
    Task DeleteAsync(DestinationContext context, DestinationStored stored, CancellationToken cancellation);

    /// <summary>Who or where this connection reaches, in a few words ("anthony@example.com", "bucket shots in us-east-1").</summary>
    Task<string> DescribeAsync(DestinationContext context, CancellationToken cancellation);
}
