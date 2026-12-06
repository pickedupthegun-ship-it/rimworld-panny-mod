// 类型转发外壳：让按"真 UnityEngine"编译的 CE 程序集，在本移植版里解析到 UnityStubs 的同名类型。
// 只转发确实存在于 UnityStubs 的类型；新增按需补。
using UnityEngine;

[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Vector2))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Vector3))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Vector4))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Quaternion))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Matrix4x4))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Color))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Color32))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Rect))]
[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Mathf))]
