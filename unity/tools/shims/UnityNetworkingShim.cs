// UnityEngine.Networking 最小形状桩：使 UnityAssetLoader 与 UnityWebRequestRawTransport 可在无 Unity 环境下编译校验。
#nullable enable
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    /// <summary>Unity 网络可达性枚举形状桩。</summary>
    public enum NetworkReachability
    {
        NotReachable = 0,
        ReachableViaCarrierDataNetwork = 1,
        ReachableViaLocalAreaNetwork = 2
    }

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
    public class DownloadHandler : IDisposable
    {
        public byte[] data { get; } = Array.Empty<byte>();

        public void Dispose()
        {
        }
    }

    public sealed class DownloadHandlerBuffer : DownloadHandler
    {
    }

    public class DownloadHandlerScript : DownloadHandler
    {
        public DownloadHandlerScript()
        {
        }

        public DownloadHandlerScript(byte[] preallocatedBuffer)
        {
        }

        protected virtual void ReceiveContentLengthHeader(ulong contentLength)
        {
        }

        protected virtual bool ReceiveData(byte[] data, int dataLength)
        {
            return true;
        }
    }

    public class UploadHandler : IDisposable
    {
        public void Dispose()
        {
        }
    }

    public sealed class UploadHandlerRaw : UploadHandler
    {
        public UploadHandlerRaw(byte[] data)
        {
        }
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

        public UnityWebRequest()
        {
        }

        public UnityWebRequest(string url, string method)
        {
        }

        public Result result { get; private set; } = Result.Success;

        public long responseCode { get; private set; } = 200;

        public string error { get; private set; } = string.Empty;

        public int timeout { get; set; }

        public DownloadHandler? downloadHandler { get; set; } = new DownloadHandler();

        public UploadHandler? uploadHandler { get; set; }

        public static UnityWebRequest Get(string uri)
        {
            return new UnityWebRequest();
        }

        public static UnityWebRequest Head(string uri)
        {
            return new UnityWebRequest();
        }

        public void SetRequestHeader(string name, string value)
        {
        }

        public string? GetResponseHeader(string name)
        {
            return null;
        }

        public Dictionary<string, string>? GetResponseHeaders()
        {
            return null;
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
