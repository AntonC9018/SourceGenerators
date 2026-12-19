using System;

namespace SourceGeneration.Testing;

/// <summary>The package did not behave as a test expects.</summary>
public sealed class AnalyzerPackageTestException(string message) : Exception(message);
