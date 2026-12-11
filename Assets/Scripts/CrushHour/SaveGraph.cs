using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using UnityEngine;

namespace CrushHour
{
    /// <summary>
    /// Binary snapshot of the game's plain C# state (the round save, <see cref="RoundSave"/>). It walks the fields of the
    /// objects it is given by reflection and writes every value it understands: numbers, strings, enums, Unity vectors and
    /// colours, arrays, List / HashSet / Queue / Dictionary, <see cref="System.Random"/> (so the round continues with the
    /// same random numbers) and any class or struct of the CrushHour namespace. Scene objects (anything deriving from
    /// <see cref="UnityEngine.Object"/>), delegates and Unity classes such as GUIStyle are left out: the views are rebuilt
    /// after a load instead (<c>CrushHourGame.RestoreViewsAfterLoad</c>).
    /// <para>
    /// Every value carries a tag and every field its name, so a save survives added or removed fields (an unknown field is
    /// read and dropped, a missing one keeps the value of the fresh round). Objects keep their identity: something shared
    /// (an incident's door that is also in the venue's list) is written once and comes back shared. Loading fills the
    /// objects that are already there whenever the type matches (the venue, the crowd, the units of the fresh round), so
    /// whatever they point to outside the snapshot (a unit's model, the crowd renderer's link to the simulation) stays.
    /// </para>
    /// </summary>
    public sealed class SaveGraph
    {
        enum Tag : byte
        {
            Null, Skip, Ref, Bool, Byte, Short, Char, Int, UInt, Long, ULong, Float, Double, String, Enum,
            Vec2, Vec3, Vec2Int, Color, Quat,
            FloatArray, IntArray, BoolArray, ByteArray, Vec2Array, Array, List, Set, Queue, Dict, Object, Struct,
            SByte, UShort, SByteArray, UShortArray,
        }

        sealed class RefEq : IEqualityComparer<object>
        {
            public static readonly RefEq Instance = new();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }

        readonly BinaryWriter w;
        readonly BinaryReader r;
        readonly Dictionary<object, int> ids = new(RefEq.Instance);
        readonly List<object> objects = new();
        readonly HashSet<object> claimed = new(RefEq.Instance);
        // Type names are written once per file, then by number (a log line's tuple type would otherwise repeat each time).
        readonly Dictionary<Type, int> typeIds = new();
        readonly List<Type> typesRead = new();

        public SaveGraph(BinaryWriter writer) { w = writer; }
        public SaveGraph(BinaryReader reader) { r = reader; }

        // ================================================================ Which types are saved

        static readonly Dictionary<Type, bool> supported = new();
        static readonly Dictionary<Type, FieldInfo[]> fieldCache = new();
        static readonly Dictionary<Type, Dictionary<string, FieldInfo>> fieldByKey = new();
        static readonly Dictionary<string, Type> typeByName = new();

        static readonly HashSet<Type> unityStructs = new()
        {
            typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Vector2Int), typeof(Vector3Int), typeof(Quaternion),
            typeof(Color), typeof(Color32), typeof(Rect), typeof(RectInt), typeof(Bounds), typeof(BoundsInt), typeof(Pose),
        };

        public static bool Supported(Type t)
        {
            if (t == null) return false;
            if (supported.TryGetValue(t, out bool known)) return known;
            supported[t] = true; // types that contain themselves (a node with a list of nodes)
            bool ok = Compute(t);
            supported[t] = ok;
            return ok;
        }

        static bool Compute(Type t)
        {
            if (t.IsPrimitive)
                return t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(char) || t == typeof(int) ||
                       t == typeof(uint) || t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double);
            if (t == typeof(string) || t.IsEnum) return true;
            if (typeof(UnityEngine.Object).IsAssignableFrom(t) || typeof(Delegate).IsAssignableFrom(t)) return false;
            if (t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr)) return false;
            if (t.IsArray) return t.GetArrayRank() == 1 && Supported(t.GetElementType());
            if (t == typeof(System.Random)) return true;
            if (unityStructs.Contains(t)) return true;
            if (t.IsGenericType)
            {
                var g = t.GetGenericTypeDefinition();
                var args = t.GetGenericArguments();
                if (g == typeof(List<>) || g == typeof(HashSet<>) || g == typeof(Queue<>) || g == typeof(Nullable<>)) return Supported(args[0]);
                if (g == typeof(Dictionary<,>)) return Supported(args[0]) && Supported(args[1]);
                if (t.IsValueType && t.FullName != null && t.FullName.StartsWith("System.ValueTuple`"))
                {
                    foreach (var a in args) if (!Supported(a)) return false;
                    return true;
                }
                return false;
            }
            // Our own classes and structs (nested ones report the namespace of the class they're in).
            if (t.Namespace != "CrushHour") return false;
            if (t.Name.Contains("<") || t.IsDefined(typeof(CompilerGeneratedAttribute), false)) return false;
            return true;
        }

        /// <summary>Instance fields (public and private, base classes too) whose declared type is saved.</summary>
        static FieldInfo[] Fields(Type t)
        {
            if (fieldCache.TryGetValue(t, out var cached)) return cached;
            var list = new List<FieldInfo>();
            var map = new Dictionary<string, FieldInfo>();
            for (var type = t; type != null && type != typeof(object) && type != typeof(ValueType); type = type.BaseType)
            {
                foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!Supported(f.FieldType)) continue;
                    string key = Key(t, f);
                    if (map.ContainsKey(key)) continue;
                    map[key] = f;
                    list.Add(f);
                }
            }
            fieldByKey[t] = map;
            return fieldCache[t] = list.ToArray();
        }

        /// <summary>A field's name in the file: inherited fields are prefixed with their class, so a base and a derived field can share a name.</summary>
        static string Key(Type t, FieldInfo f) => f.DeclaringType == t ? f.Name : f.DeclaringType.Name + "." + f.Name;

        static FieldInfo FieldFor(Type t, string key)
        {
            Fields(t);
            return fieldByKey[t].TryGetValue(key, out var f) ? f : null;
        }

        /// <summary>A field of a root object (a MonoBehaviour, which isn't itself saved) by its plain name.</summary>
        static FieldInfo RootField(Type t, string name)
        {
            for (var type = t; type != null && type != typeof(object); type = type.BaseType)
            {
                var f = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        static string TypeName(Type t) => t.FullName + ", " + t.Assembly.GetName().Name;

        static Type ResolveType(string name)
        {
            if (typeByName.TryGetValue(name, out var t)) return t;
            try { t = Type.GetType(name, false); }
            catch { t = null; }
            return typeByName[name] = t;
        }

        static object NewInstance(Type t)
        {
            if (t.IsValueType) return Activator.CreateInstance(t);
            var ctor = t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            return ctor != null ? ctor.Invoke(null) : FormatterServices.GetUninitializedObject(t);
        }

        // ================================================================ Roots

        /// <summary>Writes the named fields of <paramref name="root"/> (a MonoBehaviour: the root itself isn't a saved type).</summary>
        public void WriteRoot(object root, IList<string> fieldNames)
        {
            var t = root.GetType();
            w.Write(fieldNames.Count);
            foreach (string name in fieldNames)
            {
                w.Write(name);
                var f = RootField(t, name);
                if (f == null || !Supported(f.FieldType))
                {
                    if (f == null) Debug.LogWarning($"Crush Hour save: {t.Name} has no field '{name}'.");
                    w.Write((byte)Tag.Skip);
                    continue;
                }
                Write(f.GetValue(root));
            }
        }

        /// <summary>Reads what <see cref="WriteRoot"/> wrote back into <paramref name="root"/>'s fields.</summary>
        public void ReadRoot(object root)
        {
            var t = root.GetType();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string name = r.ReadString();
                var f = RootField(t, name);
                if (f == null || !Supported(f.FieldType)) { Read(typeof(object), null); continue; }
                Assign(f, root, Read(f.FieldType, f.GetValue(root)));
            }
        }

        /// <summary>One value of a saved type (used for the header-less extras, e.g. the control room snapshot).</summary>
        public void WriteValue(object value) => Write(value);
        public T ReadValue<T>(T existing) => Read(typeof(T), existing) is T value ? value : existing;

        static void Assign(FieldInfo f, object target, object value)
        {
            var current = f.GetValue(target);
            if (!f.FieldType.IsValueType && ReferenceEquals(current, value)) return;
            if (value == null && f.FieldType.IsValueType && Nullable.GetUnderlyingType(f.FieldType) == null) return;
            f.SetValue(target, value);
        }

        // ================================================================ Writing

        void Write(object value)
        {
            if (value == null) { w.Write((byte)Tag.Null); return; }
            var t = value.GetType();
            switch (value)
            {
                case bool v: w.Write((byte)Tag.Bool); w.Write(v); return;
                case byte v: w.Write((byte)Tag.Byte); w.Write(v); return;
                case sbyte v: w.Write((byte)Tag.SByte); w.Write(v); return;
                case ushort v: w.Write((byte)Tag.UShort); w.Write(v); return;
                case short v: w.Write((byte)Tag.Short); w.Write(v); return;
                case char v: w.Write((byte)Tag.Char); w.Write((ushort)v); return;
                case int v: w.Write((byte)Tag.Int); w.Write(v); return;
                case uint v: w.Write((byte)Tag.UInt); w.Write(v); return;
                case long v: w.Write((byte)Tag.Long); w.Write(v); return;
                case ulong v: w.Write((byte)Tag.ULong); w.Write(v); return;
                case float v: w.Write((byte)Tag.Float); w.Write(v); return;
                case double v: w.Write((byte)Tag.Double); w.Write(v); return;
                case string v: w.Write((byte)Tag.String); w.Write(v); return;
                case Vector2 v: w.Write((byte)Tag.Vec2); w.Write(v.x); w.Write(v.y); return;
                case Vector3 v: w.Write((byte)Tag.Vec3); w.Write(v.x); w.Write(v.y); w.Write(v.z); return;
                case Vector2Int v: w.Write((byte)Tag.Vec2Int); w.Write(v.x); w.Write(v.y); return;
                case Color v: w.Write((byte)Tag.Color); w.Write(v.r); w.Write(v.g); w.Write(v.b); w.Write(v.a); return;
                case Quaternion v: w.Write((byte)Tag.Quat); w.Write(v.x); w.Write(v.y); w.Write(v.z); w.Write(v.w); return;
            }
            if (t.IsEnum) { w.Write((byte)Tag.Enum); w.Write(Convert.ToInt64(value)); return; }
            if (!Supported(t)) { w.Write((byte)Tag.Skip); return; }

            if (t.IsValueType)
            {
                WriteFields((byte)Tag.Struct, value, t);
                return;
            }

            // Reference types: once, then by id.
            if (ids.TryGetValue(value, out int id))
            {
                w.Write((byte)Tag.Ref);
                w.Write(id);
                return;
            }
            id = objects.Count;
            ids[value] = id;
            objects.Add(value);

            switch (value)
            {
                case float[] a: w.Write((byte)Tag.FloatArray); w.Write(id); w.Write(a.Length); foreach (var x in a) w.Write(x); return;
                case int[] a: w.Write((byte)Tag.IntArray); w.Write(id); w.Write(a.Length); foreach (var x in a) w.Write(x); return;
                case bool[] a: w.Write((byte)Tag.BoolArray); w.Write(id); w.Write(a.Length); foreach (var x in a) w.Write(x); return;
                case byte[] a: w.Write((byte)Tag.ByteArray); w.Write(id); w.Write(a.Length); w.Write(a); return;
                case sbyte[] a: w.Write((byte)Tag.SByteArray); w.Write(id); w.Write(a.Length); foreach (var x in a) w.Write(x); return;
                case ushort[] a: w.Write((byte)Tag.UShortArray); w.Write(id); w.Write(a.Length); foreach (var x in a) w.Write(x); return;
                case Vector2[] a: w.Write((byte)Tag.Vec2Array); w.Write(id); w.Write(a.Length); foreach (var x in a) { w.Write(x.x); w.Write(x.y); } return;
            }
            if (t.IsArray)
            {
                var a = (Array)value;
                w.Write((byte)Tag.Array); w.Write(id); w.Write(a.Length);
                foreach (var x in a) Write(x);
                return;
            }
            if (t.IsGenericType)
            {
                var g = t.GetGenericTypeDefinition();
                if (g == typeof(List<>))
                {
                    var list = (IList)value;
                    w.Write((byte)Tag.List); w.Write(id); w.Write(list.Count);
                    foreach (var x in list) Write(x);
                    return;
                }
                if (g == typeof(HashSet<>) || g == typeof(Queue<>))
                {
                    var items = new List<object>();
                    foreach (var x in (IEnumerable)value) items.Add(x);
                    w.Write((byte)(g == typeof(HashSet<>) ? Tag.Set : Tag.Queue)); w.Write(id); w.Write(items.Count);
                    foreach (var x in items) Write(x);
                    return;
                }
                if (g == typeof(Dictionary<,>))
                {
                    var dict = (IDictionary)value;
                    w.Write((byte)Tag.Dict); w.Write(id); w.Write(dict.Count);
                    foreach (DictionaryEntry e in dict) { Write(e.Key); Write(e.Value); }
                    return;
                }
            }
            WriteFields((byte)Tag.Object, value, t, id);
        }

        void WriteFields(byte tag, object value, Type t, int id = -1)
        {
            w.Write(tag);
            if (tag == (byte)Tag.Object) w.Write(id);
            WriteType(t);
            var fields = Fields(t);
            w.Write(fields.Length);
            foreach (var f in fields)
            {
                w.Write(Key(t, f));
                Write(f.GetValue(value));
            }
        }

        void WriteType(Type t)
        {
            if (typeIds.TryGetValue(t, out int index)) { w.Write(index); return; }
            index = typeIds.Count;
            typeIds[t] = index;
            w.Write(index);
            w.Write(TypeName(t));
        }

        // ================================================================ Reading

        Type ReadType()
        {
            int index = r.ReadInt32();
            if (index < typesRead.Count) return typesRead[index];
            if (index != typesRead.Count) throw new InvalidDataException($"Save type table out of order ({index}).");
            var t = ResolveType(r.ReadString());
            typesRead.Add(t);
            return t;
        }

        /// <summary>
        /// Reads one value. <paramref name="declared"/> is the type it goes into (typeof(object) = read and drop);
        /// <paramref name="existing"/> is what is there now, filled in place when it fits.
        /// </summary>
        object Read(Type declared, object existing)
        {
            var tag = (Tag)r.ReadByte();
            switch (tag)
            {
                case Tag.Null: return null;
                case Tag.Skip: return existing;
                case Tag.Ref:
                {
                    int id = r.ReadInt32();
                    var o = id >= 0 && id < objects.Count ? objects[id] : null;
                    return o != null && declared.IsInstanceOfType(o) ? o : existing;
                }
                case Tag.Bool: return Fit(r.ReadBoolean(), declared, existing);
                case Tag.Byte: return Fit(r.ReadByte(), declared, existing);
                case Tag.SByte: return Fit(r.ReadSByte(), declared, existing);
                case Tag.UShort: return Fit(r.ReadUInt16(), declared, existing);
                case Tag.Short: return Fit(r.ReadInt16(), declared, existing);
                case Tag.Char: return Fit((char)r.ReadUInt16(), declared, existing);
                case Tag.Int: return Fit(r.ReadInt32(), declared, existing);
                case Tag.UInt: return Fit(r.ReadUInt32(), declared, existing);
                case Tag.Long: return Fit(r.ReadInt64(), declared, existing);
                case Tag.ULong: return Fit(r.ReadUInt64(), declared, existing);
                case Tag.Float: return Fit(r.ReadSingle(), declared, existing);
                case Tag.Double: return Fit(r.ReadDouble(), declared, existing);
                case Tag.String: return Fit(r.ReadString(), declared, existing);
                case Tag.Enum:
                {
                    long v = r.ReadInt64();
                    var target = Nullable.GetUnderlyingType(declared) ?? declared;
                    if (target.IsEnum) return Enum.ToObject(target, v);
                    return Fit(v, declared, existing);
                }
                case Tag.Vec2: return Fit(new Vector2(r.ReadSingle(), r.ReadSingle()), declared, existing);
                case Tag.Vec3: return Fit(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), declared, existing);
                case Tag.Vec2Int: return Fit(new Vector2Int(r.ReadInt32(), r.ReadInt32()), declared, existing);
                case Tag.Color: return Fit(new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), declared, existing);
                case Tag.Quat: return Fit(new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), declared, existing);

                case Tag.FloatArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((float[])a)[i] = r.ReadSingle(), typeof(float));
                case Tag.IntArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((int[])a)[i] = r.ReadInt32(), typeof(int));
                case Tag.BoolArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((bool[])a)[i] = r.ReadBoolean(), typeof(bool));
                case Tag.ByteArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((byte[])a)[i] = r.ReadByte(), typeof(byte));
                case Tag.SByteArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((sbyte[])a)[i] = r.ReadSByte(), typeof(sbyte));
                case Tag.UShortArray: return ReadPrimitiveArray(declared, existing, (a, i) => ((ushort[])a)[i] = r.ReadUInt16(), typeof(ushort));
                case Tag.Vec2Array: return ReadPrimitiveArray(declared, existing, (a, i) => ((Vector2[])a)[i] = new Vector2(r.ReadSingle(), r.ReadSingle()), typeof(Vector2));

                case Tag.Array: return ReadArray(declared, existing);
                case Tag.List: return ReadList(declared, existing);
                case Tag.Set: return ReadSetOrQueue(declared, existing, typeof(HashSet<>), "Add");
                case Tag.Queue: return ReadSetOrQueue(declared, existing, typeof(Queue<>), "Enqueue");
                case Tag.Dict: return ReadDict(declared, existing);
                case Tag.Object: return ReadObject(declared, existing, r.ReadInt32());
                case Tag.Struct: return ReadObject(declared, existing, -1);
                default: throw new InvalidDataException($"Unknown save tag {(byte)tag}.");
            }
        }

        /// <summary>A plain value into a field of <paramref name="declared"/> type (converted between number types; kept if it doesn't fit).</summary>
        static object Fit(object value, Type declared, object existing)
        {
            if (declared == typeof(object)) return value;
            var target = Nullable.GetUnderlyingType(declared) ?? declared;
            if (target.IsInstanceOfType(value)) return value;
            try
            {
                if (target.IsEnum) return Enum.ToObject(target, value);
                if (target.IsPrimitive && value is IConvertible) return Convert.ChangeType(value, target);
            }
            catch { }
            return existing;
        }

        /// <summary>The object already in the field, if it is the right type and nothing else has been loaded into it.</summary>
        bool Reusable(object existing, Type type) => existing != null && existing.GetType() == type && !claimed.Contains(existing);

        object ReadPrimitiveArray(Type declared, object existing, Action<Array, int> readOne, Type element)
        {
            int id = r.ReadInt32(), n = r.ReadInt32();
            var arrayType = element.MakeArrayType();
            bool fits = declared.IsAssignableFrom(arrayType);
            Array target = fits && Reusable(existing, arrayType) && ((Array)existing).Length == n ? (Array)existing : Array.CreateInstance(element, n);
            Reserve(id, target);
            for (int i = 0; i < n; i++) readOne(target, i);
            return fits ? target : existing;
        }

        object ReadArray(Type declared, object existing)
        {
            int id = r.ReadInt32(), n = r.ReadInt32();
            var element = declared.IsArray ? declared.GetElementType() : null;
            if (element == null)
            {
                Reserve(id, null);
                for (int i = 0; i < n; i++) Read(typeof(object), null);
                return existing;
            }
            var target = Reusable(existing, declared) && ((Array)existing).Length == n ? (Array)existing : Array.CreateInstance(element, n);
            Reserve(id, target);
            for (int i = 0; i < n; i++) target.SetValue(Read(element, target.GetValue(i)), i);
            return target;
        }

        object ReadList(Type declared, object existing)
        {
            int id = r.ReadInt32(), n = r.ReadInt32();
            bool known = declared.IsGenericType && declared.GetGenericTypeDefinition() == typeof(List<>);
            if (!known)
            {
                Reserve(id, null);
                for (int i = 0; i < n; i++) Read(typeof(object), null);
                return existing;
            }
            var element = declared.GetGenericArguments()[0];
            var list = (IList)(Reusable(existing, declared) ? existing : NewInstance(declared));
            Reserve(id, list);
            var old = new List<object>();
            foreach (var x in list) old.Add(x);
            list.Clear();
            for (int i = 0; i < n; i++)
            {
                var item = Read(element, i < old.Count ? old[i] : null);
                if (item == null && element.IsValueType) item = Activator.CreateInstance(element);
                list.Add(item);
            }
            return list;
        }

        object ReadSetOrQueue(Type declared, object existing, Type generic, string addMethod)
        {
            int id = r.ReadInt32(), n = r.ReadInt32();
            bool known = declared.IsGenericType && declared.GetGenericTypeDefinition() == generic;
            if (!known)
            {
                Reserve(id, null);
                for (int i = 0; i < n; i++) Read(typeof(object), null);
                return existing;
            }
            var element = declared.GetGenericArguments()[0];
            var target = Reusable(existing, declared) ? existing : NewInstance(declared);
            Reserve(id, target);
            declared.GetMethod("Clear").Invoke(target, null);
            var add = declared.GetMethod(addMethod);
            var args = new object[1];
            for (int i = 0; i < n; i++)
            {
                args[0] = Read(element, null);
                if (args[0] == null && element.IsValueType) continue;
                add.Invoke(target, args);
            }
            return target;
        }

        object ReadDict(Type declared, object existing)
        {
            int id = r.ReadInt32(), n = r.ReadInt32();
            bool known = declared.IsGenericType && declared.GetGenericTypeDefinition() == typeof(Dictionary<,>);
            if (!known)
            {
                Reserve(id, null);
                for (int i = 0; i < n; i++) { Read(typeof(object), null); Read(typeof(object), null); }
                return existing;
            }
            var args = declared.GetGenericArguments();
            var dict = (IDictionary)(Reusable(existing, declared) ? existing : NewInstance(declared));
            Reserve(id, dict);
            dict.Clear();
            for (int i = 0; i < n; i++)
            {
                var key = Read(args[0], null);
                var value = Read(args[1], null);
                if (key == null) continue;
                if (value == null && args[1].IsValueType) value = Activator.CreateInstance(args[1]);
                dict[key] = value;
            }
            return dict;
        }

        object ReadObject(Type declared, object existing, int id)
        {
            var type = ReadType();
            int n = r.ReadInt32();
            bool usable = type != null && Supported(type) && (declared == typeof(object) ? false : (Nullable.GetUnderlyingType(declared) ?? declared).IsAssignableFrom(type));
            if (!usable)
            {
                if (id >= 0) Reserve(id, null);
                for (int i = 0; i < n; i++) { r.ReadString(); Read(typeof(object), null); }
                return existing;
            }

            object target;
            if (type.IsValueType)
                target = existing != null && existing.GetType() == type ? existing : Activator.CreateInstance(type); // a boxed copy
            else
            {
                target = Reusable(existing, type) ? existing : NewInstance(type);
                Reserve(id, target);
            }
            for (int i = 0; i < n; i++)
            {
                string key = r.ReadString();
                var f = FieldFor(type, key);
                if (f == null) { Read(typeof(object), null); continue; }
                Assign(f, target, Read(f.FieldType, f.GetValue(target)));
            }
            return target;
        }

        void Reserve(int id, object o)
        {
            while (objects.Count <= id) objects.Add(null);
            objects[id] = o;
            if (o != null) claimed.Add(o);
        }
    }
}
