// UnityEngine.Networking 最小形状桩：使 UnityAssetLoader 的 UnityWebRequest 异步分支可在无 Unity 环境下编译校验。
#nullable enable
using System;

namespace UnityEngine
{
    /// <summary>Unity 异步操作最小形状桩。</summary>
    public class AsyncOperation
    {
        public bool isDone { get; protected set; }

        public float progress { get; protected set; }

        public bool allowSceneActivation { get; set; } = true;

        public event Action<AsyncOperation>? completed;

        protected void InvokeCompleted()
        {
            completed?.Invoke(this);
        }
    }
}

namespace UnityEngine.Networking
{
    public sealed class DownloadHandler
    {
        public byte[] data { get; } = Array.Empty<byte>();
    }

    public sealed class UnityWebRequestAsyncOperation : UnityEngine.AsyncOperation
    {
    }

    public sealed class UnityWebRequest : IDisposable
    {
        public enum Result
        {
            InProgress = 0,
            Success = 1,
            ConnectionError = 2,
            ProtocolError = 3,
            DataProcessingError = 4
        }

        public Result result { get; private set; } = Result.Success;

        public long responseCode { get; private set; } = 200;

        public string error { get; private set; } = string.Empty;

        public DownloadHandler? downloadHandler { get; private set; } = new DownloadHandler();

        public static UnityWebRequest Get(string uri)
        {
            return new UnityWebRequest();
        }

        public static UnityWebRequest Head(string uri)
        {
            return new UnityWebRequest();
        }

        public UnityWebRequestAsyncOperation SendWebRequest()
        {
            return new UnityWebRequestAsyncOperation();
        }

        public void Abort()
        {
            result = Result.ConnectionError;
            error = "Request aborted";
        }

        public void Dispose()
        {
        }
    }
}
