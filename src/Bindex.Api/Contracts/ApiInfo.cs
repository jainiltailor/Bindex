namespace Bindex.Api.Contracts;

/// <summary>Basic facts about the running API, used by the web app and health tooling.</summary>
public sealed record ApiInfo(string Name, string Version, string Environment);
