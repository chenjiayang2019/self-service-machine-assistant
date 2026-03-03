namespace ThisDLL.Core.Exceptions
{
    public class DllLoadException : Exception
    {
        public string DllPath { get; }
        public DllLoadErrorType ErrorType { get; }

        public DllLoadException(string message, string dllPath, DllLoadErrorType errorType) 
            : base(message)
        {
            DllPath = dllPath;
            ErrorType = errorType;
        }
    }

    public enum DllLoadErrorType
    {
        FileNotFound,
        InvalidPath,
        FunctionNotFound,
        DllNotFound,
        AccessViolation,
        InvalidSignature,
        Timeout,
        Unknown
    }
}
