using System.Text.Json.Serialization.Metadata;

namespace Frame;

/// <summary>Register the commands exposed by a window without requiring a native window during tooling.</summary>
public interface IFrameBindings
{
    /// <inheritdoc cref="FrameWindow.Bind"/>
    void Bind(string command, Func<string?> handler);

    /// <inheritdoc cref="FrameWindow.BindAsync{TRequest,TResponse}"/>
    void BindAsync<TRequest, TResponse>(string command, JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TResponse> responseType, Func<TRequest, CancellationToken, ValueTask<TResponse>> handler);
}
