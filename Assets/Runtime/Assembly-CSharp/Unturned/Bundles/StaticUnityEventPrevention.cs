////////////////////////////////////////////////////////////////////////////////////////
// This file is part of the U3 SDK: https://github.com/smartlydressedgames/u3-sdk/    //
// Please refer to the included LICENSE.txt for copyright notice and license details. //
////////////////////////////////////////////////////////////////////////////////////////
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;

namespace SDG.Unturned
{
	public static class StaticUnityEventPrevention
	{
		/// <summary>
		/// Check gameObject (and children) components for any unity events calling static methods (exploitable).
		/// </summary>
		/// <returns>True if nothing was found.</returns>
		public static bool Validate(GameObject gameObject)
		{
			bool result = true;

			// We can't keep visitedGameObjects in case gameObject is reloaded with the same instance ID.
			visitedGameObjects.Clear();
			pendingValidation.Clear();
			AddGameObjectToValidate(gameObject);

			while (pendingValidation.TryDequeue(out GameObject rootGameObject))
			{
				components.Clear();
				rootGameObject.GetComponentsInChildren(/*includeInactive*/ true, components);

				foreach (MonoBehaviour component in components)
				{
					if (component == null)
					{
						// Can be null if component's script is missing.
						continue;
					}

					result &= ValidateFields(component, component, null);
				}
			}

			return result;
		}

		private static void AddGameObjectToValidate(GameObject rootGameObject)
		{
			if (visitedGameObjects.Add(rootGameObject.GetInstanceID()))
			{
				pendingValidation.Enqueue(rootGameObject);
			}
		}

		private static bool ValidateFields(object owner, MonoBehaviour component, FieldInfo componentField)
		{
			TypeInfo ownerInfo = GetTypeInfo(owner.GetType());
			if (ownerInfo.fields == null)
				return true;

			bool result = true;
			foreach (FieldInfo field in ownerInfo.fields)
			{
				result &= ValidateFieldValue(field.GetValue(owner), component, componentField ?? field);
			}
			return result;
		}

		private static bool ValidateFieldValue(object value, MonoBehaviour component, FieldInfo componentField)
		{
			if (value == null)
				return true;

			if (value is Object obj)
			{
				if (obj != null)
				{
					if (obj is Component referencedComponent)
					{
						AddGameObjectToValidate(referencedComponent.transform.root.gameObject);
					}
					else if (obj is GameObject referencedGameObject)
					{
						AddGameObjectToValidate(referencedGameObject.transform.root.gameObject);
					}
				}
				return true;
			}

			bool result = true;

			if (value is IList list)
			{
				foreach (object element in list)
				{
					result &= ValidateFieldValue(element, component, componentField);
				}
				return result;
			}

			if (value is UnityEventBase unityEvent)
			{
				result &= ValidatePersistentCalls(unityEvent, component, componentField);
			}

			// For UnityEvents this finds the target and argument of each persistent call.
			result &= ValidateFields(value, component, componentField);
			return result;
		}

		private static bool ValidatePersistentCalls(UnityEventBase unityEvent, MonoBehaviour component, FieldInfo componentField)
		{
			bool result = true;
			object persistentCallGroup = m_PersistentCalls.GetValue(unityEvent);
			Debug.Assert(persistentCallGroup != null);

			for (int index = 0; index < unityEvent.GetPersistentEventCount(); ++index)
			{
				if (!ValidateUnityEvent(unityEvent, persistentCallGroup, index, out string reason))
				{
					// We can only log a helpful message if we have some context of which object this is.
					if (!string.IsNullOrEmpty(reason) && Assets.shouldValidateAssets && (Assets.currentAsset != null || Assets.currentMasterBundle != null))
					{
						UnturnedLog.warn($"Deactivating UnityEvent {component.GetSceneHierarchyPath()} {component.GetType()} {componentField.Name} Reason: {reason} (Asset: {Assets.currentAsset?.FriendlyNameWithFriendlyType} Bundle: {Assets.currentMasterBundle?.assetBundleName})");
					}

					unityEvent.SetPersistentListenerState(index, UnityEventCallState.Off);
					result = false;
				}
			}

			return result;
		}

		private static bool IsTypeAllowed(System.Type type)
		{
			return typeof(Component).IsAssignableFrom(type)
				|| type == typeof(Transform)
				|| type == typeof(GameObject)
				|| type == typeof(Material);
		}

		private static bool ValidateUnityEvent(UnityEventBase unityEvent, object persistentCallGroup, int index, out string reason)
		{
			try
			{
				Object target = unityEvent.GetPersistentTarget(index);
				if (target == null)
				{
					reason = "null target object";
					return false;
				}

				string methodName = unityEvent.GetPersistentMethodName(index);
				if (string.IsNullOrEmpty(methodName))
				{
					reason = "empty method name";
					return false;
				}

				System.Type targetActualType = target.GetType();
				if (!IsTypeAllowed(targetActualType))
				{
					// Avoid somehow PersistentCall.targetAssemblyTypeName resolving unexpected type.
					reason = $"target type {targetActualType} is not allowed (if valid, please open an issue)";
					return false;
				}

				oneArgument[0] = index;
				object persistentCall = GetListener.Invoke(persistentCallGroup, oneArgument);
				if (persistentCall == null)
				{
					reason = "null persistent call (shouldn't happen?)";
					return false;
				}

				// targetTypeName CAN be empty if target object is assigned
				string targetTypeName = m_TargetAssemblyTypeName.GetValue(persistentCall) as string;
				if (!string.IsNullOrEmpty(targetTypeName))
				{
					System.Type serializedTargetType = System.Type.GetType(targetTypeName, /*throwOnError*/ false);
					if (serializedTargetType == null)
					{
						reason = $"unable to resolve target type \"{targetTypeName}\"";
						return false;
					}

					if (!IsTypeAllowed(serializedTargetType))
					{
						reason = $"serialized target type {serializedTargetType} is not allowed (if valid, please open an issue)";
						return false;
					}
				}

				oneArgument[0] = persistentCall;
				MethodInfo targetMethod = FindMethod.Invoke(unityEvent, oneArgument) as MethodInfo;
				if (targetMethod == null)
				{
					reason = $"unable to find target method \"{methodName}\"";
					return false;
				}

				if (targetMethod.IsStatic)
				{
					reason = $"target method is static ({targetMethod})";
					return false;
				}

				reason = null;
				return true;
			}
			catch
			{
				reason = "threw an exception";
				return false;
			}
		}

		private static List<MonoBehaviour> components = new List<MonoBehaviour>();
		private static Queue<GameObject> pendingValidation = new Queue<GameObject>();
		private static HashSet<int> visitedGameObjects = new HashSet<int>();

		class TypeInfo
		{
			/// <summary>
			/// Fields which are, or could contain, a unity event or a reference to another prefab.
			/// Null if there are none.
			/// </summary>
			public FieldInfo[] fields;

			/// <summary>
			/// True while fields are being gathered. Only visible to types which (indirectly) contain themselves.
			/// </summary>
			public bool isGatheringFields;
		}
		private static Dictionary<System.Type, TypeInfo> cachedTypeInfo = new Dictionary<System.Type, TypeInfo>();

		private static TypeInfo GetTypeInfo(System.Type type)
		{
			TypeInfo info;
			if (cachedTypeInfo.TryGetValue(type, out info))
			{
				return info;
			}

			info = new TypeInfo();
			info.isGatheringFields = true;
			cachedTypeInfo.Add(type, info);

			// Not recycled because CanContainReferences calls GetTypeInfo.
			List<FieldInfo> fields = new List<FieldInfo>();

			System.Type searchType = type;
			do
			{
				// Need to search up hierarchy to catch inherited private events.
				// For example, Image inherits MaskableGraphic.m_OnCullStateChanged which isn't
				// normally exposed to users but can be configured with the debug inspector.
				foreach (FieldInfo field in searchType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					// Some classes (e.g., uGUI Button) subclass UnityEvent.
					if (typeof(UnityEventBase).IsAssignableFrom(field.FieldType)
						|| (IsFieldSerialized(field) && CanContainReferences(field.FieldType)))
					{
						fields.Add(field);
					}
				}

				searchType = searchType.BaseType;
			}
			while (searchType != null);

			if (fields.Count > 0)
			{
				info.fields = fields.ToArray();
			}

			info.isGatheringFields = false;
			return info;
		}

		private static bool IsFieldSerialized(FieldInfo field)
		{
			if (field.IsInitOnly || field.IsNotSerialized)
				return false;

			return field.IsPublic || field.IsDefined(typeof(SerializeField), /*inherit*/ false);
		}

		/// <summary>
		/// Could a serialized field of this type contain a UnityEvent or a prefab reference?
		/// </summary>
		private static bool CanContainReferences(System.Type type)
		{
			if (type.IsArray)
			{
				type = type.GetElementType();
			}
			else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
			{
				type = type.GetGenericArguments()[0];
			}

			if (typeof(Object).IsAssignableFrom(type))
			{
				// Other types (e.g., Material) can't contain components.
				return type == typeof(Object) || type == typeof(GameObject) || typeof(Component).IsAssignableFrom(type);
			}

			if (type.IsPrimitive || type.IsEnum || type == typeof(string) || !type.IsSerializable)
				return false;

			TypeInfo info = GetTypeInfo(type);
			return info.isGatheringFields || info.fields != null;
		}

		private static FieldInfo m_PersistentCalls;
		private static MethodInfo GetListener;
		private static MethodInfo FindMethod;
		private static object[] oneArgument;
		private static FieldInfo m_TargetAssemblyTypeName;

		static StaticUnityEventPrevention()
		{
			m_PersistentCalls = typeof(UnityEventBase).GetField("m_PersistentCalls", BindingFlags.Instance | BindingFlags.NonPublic);
			Debug.Assert(m_PersistentCalls != null, "found m_PersistentCalls");
			System.Type persistentCallGroupType = System.Type.GetType("UnityEngine.Events.PersistentCallGroup, UnityEngine.CoreModule, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null", /*throwOnError*/ true);
			Debug.Assert(persistentCallGroupType != null, "found persistentCallGroupType");
			GetListener = persistentCallGroupType.GetMethod("GetListener", new System.Type[] { typeof(int) });
			Debug.Assert(GetListener != null, "found GetListener");
			oneArgument = new object[1];
			System.Type persistentCallType = System.Type.GetType("UnityEngine.Events.PersistentCall, UnityEngine.CoreModule, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null");
			Debug.Assert(persistentCallType != null, "found persistentCallType");
			m_TargetAssemblyTypeName = persistentCallType.GetField("m_TargetAssemblyTypeName", BindingFlags.Instance | BindingFlags.NonPublic);
			Debug.Assert(m_TargetAssemblyTypeName != null, "found m_TargetAssemblyTypeName");
			FindMethod = typeof(UnityEventBase).GetMethod("FindMethod", BindingFlags.Instance | BindingFlags.NonPublic, /*binder*/ null, new System.Type[] { persistentCallType }, /*modifiers*/ null);
			Debug.Assert(FindMethod != null, "found FindMethod");
		}
	}
}
