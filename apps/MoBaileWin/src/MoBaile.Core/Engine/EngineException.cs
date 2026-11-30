namespace MoBaile.Core.Engine;

/// <summary>De onde veio a falha de uma chamada ao motor.</summary>
public enum EngineFailure
{
    /// <summary>Erro de domínio (-32000), com <see cref="EngineException.Code"/> estável.</summary>
    Domain,
    /// <summary>Erro do JSON-RPC (envelope, método desconhecido, parâmetro).</summary>
    Protocol,
    /// <summary>O prazo do método estourou; o motor recebeu <c>$/cancelRequest</c>.</summary>
    Timeout,
    /// <summary>O processo do motor terminou com a chamada pendente.</summary>
    Terminated,
    /// <summary>O motor não subiu (Python ou motor não encontrados).</summary>
    NotStarted,
}

/// <summary>
/// Falha de uma chamada ao motor. O cancelamento pedido pelo front não é
/// erro: vira <see cref="OperationCanceledException"/>, que a tela não mostra.
/// </summary>
public sealed class EngineException : Exception
{
    public EngineException(EngineFailure failure, string message, string? code = null, int? rpcCode = null, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        Code = code;
        RpcCode = rpcCode;
    }

    public EngineException()
        : this(EngineFailure.Protocol, "Falha do motor.")
    {
    }

    public EngineException(string message)
        : this(EngineFailure.Protocol, message)
    {
    }

    public EngineException(string message, Exception innerException)
        : this(EngineFailure.Protocol, message, inner: innerException)
    {
    }

    public EngineFailure Failure { get; }

    /// <summary><c>data.code</c> do erro de domínio: <c>invalid_input</c>, <c>tool_not_found</c>…</summary>
    public string? Code { get; }

    /// <summary>Código numérico do JSON-RPC, quando houve resposta.</summary>
    public int? RpcCode { get; }

    /// <summary>Front e motor falam versões diferentes do contrato.</summary>
    public bool IsIncompatibleProtocol => Code == "incompatible_protocol";
}
