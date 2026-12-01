#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices;

// .NET Standard 2.1에서 record의 init 접근자를 컴파일하기 위한 표식이다.
internal static class IsExternalInit { }
#endif