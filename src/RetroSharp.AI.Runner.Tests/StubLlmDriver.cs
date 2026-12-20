namespace RetroSharp.AI.Runner.Tests;

/// <summary>A scripted model: each call records its request and answers with the handler's response.</summary>
internal sealed class StubLlmDriver : ILlmDriver
{
    private readonly Func<LlmRequest, CancellationToken, Task<LlmResponse>> handler;

    public StubLlmDriver(
        Func<LlmRequest, CancellationToken, Task<LlmResponse>> handler,
        string providerName = "stub",
        string model = "stub-model",
        bool seesPictures = true)
    {
        this.handler = handler;
        ProviderName = providerName;
        Model = model;
        SeesPictures = seesPictures;
    }

    public string ProviderName { get; }

    public string Model { get; }

    public bool SeesPictures { get; }

    public List<LlmRequest> Requests { get; } = [];

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return handler(request, cancellationToken);
    }
}
