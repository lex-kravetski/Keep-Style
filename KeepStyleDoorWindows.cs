using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace KeepStyle
{

internal static class KeepStyleDoorWindows
{
	private sealed class StairLevel
	{
		public float y;
		public int count;
		public Vector3 sum;
		public Vector3 Centre => sum / Mathf.Max(1, count);
	}

	private readonly struct StairRun
	{
		public readonly int levels;
		public readonly float rise;
		public readonly float run;
		public readonly float alignment;

		public StairRun(int levels, float rise, float run, float alignment)
		{
			this.levels = levels;
			this.rise = rise;
			this.run = run;
			this.alignment = alignment;
		}
	}

	private readonly struct DoorDetectionKey : IEquatable<DoorDetectionKey>
	{
		public readonly int prefabId;
		public readonly int x;
		public readonly int y;
		public readonly int z;

		public DoorDetectionKey(int prefabId, Vector3 direction)
		{
			this.prefabId = prefabId;
			if (direction.sqrMagnitude > 0.001f) direction.Normalize();
			x = Mathf.RoundToInt(direction.x * 1000f);
			y = Mathf.RoundToInt(direction.y * 1000f);
			z = Mathf.RoundToInt(direction.z * 1000f);
		}

		public bool Equals(DoorDetectionKey other)
		{
			return prefabId == other.prefabId && x == other.x && y == other.y && z == other.z;
		}

		public override bool Equals(object obj)
		{
			return obj is DoorDetectionKey other && Equals(other);
		}

		public override int GetHashCode()
		{
			unchecked { return (((prefabId * 397) ^ x) * 397 ^ y) * 397 ^ z; }
		}
	}

	private const float Sill = 0.9f;

	private const float Rail = 1.7f;

	private const float Floor = 3f;

	private const float Relief = 0.12f;

	private const float Tile = 6f;

	private const float MinimumDoorHeightWidthRatio = 1.25f;

	private const float MinimumDoorWidth = 0.55f;

	private const float MinimumDoorHeight = 1.4f;

	private const float FacadePlaneTolerance = 0.4f;

	private const float BalconyWallPlaneTolerance = 0.75f;

	private static readonly AccessTools.FieldRef<VPIGCatalog, Dictionary<Material, Vector2Int>> Far = AccessTools.FieldRefAccess<VPIGCatalog, Dictionary<Material, Vector2Int>>("lod1AtlasMappings");

	private static readonly Shape[] Shapes;

	private static readonly Dictionary<int, int> street;

	private static readonly Dictionary<string, int> directional = new Dictionary<string, int>();

	private static readonly Dictionary<int, float[]> facadeDepthCache = new Dictionary<int, float[]>();

	private static readonly Dictionary<DoorDetectionKey, bool> doorDetectionCache = new Dictionary<DoorDetectionKey, bool>();

	private static readonly Dictionary<Set, byte[]> rows;

	private static readonly HashSet<GameObject> adapted;

	private static readonly List<VPIGVertex> None;

	private static readonly List<Vector3> NoneThresholds = new List<Vector3>();

	public static bool Has(Set set)
	{
		return rows.ContainsKey(set);
	}

	public static byte Row(Set set, byte ground)
	{
		if (ground >= 2 || !rows.TryGetValue(set, out var value))
		{
			return 0;
		}
		return value[ground];
	}

	public static void Prepare(VPIGCatalog catalog, Assets assets)
	{
		//IL_00c8: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ce: Invalid comparison between Unknown and I4
		//IL_00d7: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ea: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f0: Invalid comparison between Unknown and I4
		street.Clear();
		directional.Clear();
		rows.Clear();
		adapted.Clear();
		
		int num = 0;
		HashSet<Set> hashSet = new HashSet<Set>();
		int count = KeepStyleDoorSoup.Geometries.Invoke(catalog).Count;
		HashSet<Material> hashSet2 = new HashSet<Material>();
		BuildingSets[] allBuildingSets = assets.allBuildingSets;
		for (int i = 0; i < allBuildingSets.Length; i++)
		{
			Set[] lod0Sets = allBuildingSets[i].lod0Sets;
			foreach (Set val in lod0Sets)
			{
				if (string.IsNullOrEmpty(val.contentID) && (UnityEngine.Object)(object)val.material != (UnityEngine.Object)null)
				{
					hashSet2.Add(val.material);
				}
			}
		}
		allBuildingSets = assets.allBuildingSets;
		foreach (BuildingSets val2 in allBuildingSets)
		{
			bool flag = (int)val2.estate <= 4;
			if ((int)val2.service != 0 || !flag || (int)val2.height == 1)
			{
				continue;
			}
			for (int k = 0; k < val2.lod0Sets.Length; k++)
			{
				Set val3 = val2.lod0Sets[k];
				if (!hashSet.Add(val3))
				{
					continue;
				}
				try
				{
					
					bool known = hashSet2.Contains(val3.material);
					byte[] array = new byte[2]
					{
						Best(catalog, val2, k, val3, known, 0),
						Best(catalog, val2, k, val3, known, 1)
					};
					foreach (byte item in new HashSet<byte>(array))
					{
						if (item > 0)
						{
							Prepare(catalog, assets, val2, k, val3, known, item);
						}
					}
					if (array[0] + array[1] > 0)
					{
						rows.Add(val3, array);
					}
					else
					{
						num++;
					}
				}
				catch (Exception)
				{
					num++;
					
				}
			}
		}
	}

	private static byte Best(VPIGCatalog catalog, BuildingSets family, int index, Set set, bool known, byte ground)
	{
		//IL_002c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0030: Unknown result type (might be due to invalid IL or missing references)
		//IL_0037: Expected I4, but got Unknown
		//IL_0042: Unknown result type (might be due to invalid IL or missing references)
		//IL_0049: Expected I4, but got Unknown
		//IL_005e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0065: Expected I4, but got Unknown
		//IL_0074: Unknown result type (might be due to invalid IL or missing references)
		//IL_0089: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bd: Expected I4, but got Unknown
		byte result = 0;
		float num = float.MaxValue;
		for (byte b = 2; b <= 5; b++)
		{
			float num2 = 0f;
			bool flag = true;
			Shape[] shapes = Shapes;
			foreach (Shape val in shapes)
			{
				if ((UnityEngine.Object)(object)set.GetSubSetOrNull((int)b, (int)val) == (UnityEngine.Object)null || (UnityEngine.Object)(object)set.GetSubSetOrNull((int)ground, (int)val) == (UnityEngine.Object)null)
				{
					flag = false;
					break;
				}
				List<VPIGVertex> list = KeepStyleDoorSoup.Read(catalog, catalog.GetPair(family, index, (int)b, (int)val).lod0GeometryId);
				int id;
				List<VPIGVertex> glass = Glass(catalog, set, b, val, out id);
				flag &= known || Clear(list, glass, val);
				List<Vector3> thresholds = known ? NoneThresholds : Thresholds(set.GetSubSetOrNull((int)b, (int)val));
				num2 += Changes(list, glass, known, thresholds);
				num2 += (known ? 0f : (1000f * Unlike(list, KeepStyleDoorSoup.Read(catalog, catalog.GetPair(family, index, (int)ground, (int)val).lod0GeometryId))));
			}
			if (flag && num2 < num - 0.01f)
			{
				num = num2;
				result = b;
			}
		}
		return result;
	}

	internal static bool Clear(List<VPIGVertex> piece, List<VPIGVertex> glass, Shape shape)
	{
		//IL_003d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0040: Unknown result type (might be due to invalid IL or missing references)
		//IL_0042: Invalid comparison between Unknown and I4
		//IL_006e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0073: Unknown result type (might be due to invalid IL or missing references)
		List<VPIGVertex> list = new List<VPIGVertex>(piece);
		list.AddRange(glass);
		int count = Facades(list).FindAll((Vector4 facade) => Mathf.Abs(facade.x) > 0.9f || Mathf.Abs(facade.z) > 0.9f).Count;
		int num = (((int)shape == 0) ? 3 : (((int)shape == 3) ? 1 : 2));
		if (count < num)
		{
			return false;
		}
		bool[] array = Balconies(piece, glass);
		float num2 = 0f;
		float num3 = 0f;
		for (int num4 = 0; num4 < list.Count; num4 += 3)
		{
			bool flag = Mathf.Abs(list[num4].normal.y) < 0.3f;
			num2 += ((array[num4 / 3] && flag) ? KeepStyleDoorSoup.Area(list, num4) : 0f);
			num3 += ((!array[num4 / 3] && flag) ? KeepStyleDoorSoup.Area(list, num4) : 0f);
		}
		return num2 < num3;
	}

	internal static float Unlike(List<VPIGVertex> a, List<VPIGVertex> b)
	{
		float[] array = Colours(a);
		float[] array2 = Colours(b);
		float num = 0f;
		for (int i = 0; i < array.Length; i++)
		{
			num += Mathf.Min(array[i], array2[i]);
		}
		return 1f - num;
	}

	private static float[] Colours(List<VPIGVertex> piece)
	{
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_001f: Unknown result type (might be due to invalid IL or missing references)
		//IL_003a: Unknown result type (might be due to invalid IL or missing references)
		//IL_003f: Unknown result type (might be due to invalid IL or missing references)
		//IL_004d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0052: Unknown result type (might be due to invalid IL or missing references)
		//IL_0061: Unknown result type (might be due to invalid IL or missing references)
		//IL_0066: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_007f: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0092: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a6: Unknown result type (might be due to invalid IL or missing references)
		float[] array = new float[256];
		float num = 0.001f;
		for (int i = 0; i < piece.Count; i += 3)
		{
			if (!(Mathf.Abs(piece[i].normal.y) > 0.3f))
			{
				float num2 = (piece[i].uv.x + piece[i + 1].uv.x + piece[i + 2].uv.x) / 3f;
				float num3 = (piece[i].uv.y + piece[i + 1].uv.y + piece[i + 2].uv.y) / 3f;
				int num4 = Mathf.Clamp((int)((num2 - Mathf.Floor(num2)) * 16f), 0, 15);
				int num5 = Mathf.Clamp((int)((num3 - Mathf.Floor(num3)) * 16f), 0, 15);
				float num6 = KeepStyleDoorSoup.Area(piece, i);
				array[num5 * 16 + num4] += num6;
				num += num6;
			}
		}
		for (int j = 0; j < array.Length; j++)
		{
			array[j] /= num;
		}
		return array;
	}

	private static void Prepare(VPIGCatalog catalog, Assets assets, BuildingSets family, int index, Set set, bool known, byte best)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_001b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0023: Unknown result type (might be due to invalid IL or missing references)
		//IL_002a: Expected I4, but got Unknown
		//IL_0057: Unknown result type (might be due to invalid IL or missing references)
		//IL_005e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0065: Expected I4, but got Unknown
		//IL_0070: Unknown result type (might be due to invalid IL or missing references)
		//IL_0077: Expected I4, but got Unknown
		//IL_0085: Unknown result type (might be due to invalid IL or missing references)
		//IL_008a: Unknown result type (might be due to invalid IL or missing references)
		//IL_008c: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b5: Unknown result type (might be due to invalid IL or missing references)
		//IL_011f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0123: Unknown result type (might be due to invalid IL or missing references)
		//IL_0129: Unknown result type (might be due to invalid IL or missing references)
		//IL_0160: Unknown result type (might be due to invalid IL or missing references)
		//IL_0165: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f2: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_024d: Unknown result type (might be due to invalid IL or missing references)
		//IL_022d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0233: Unknown result type (might be due to invalid IL or missing references)
		//IL_0252: Unknown result type (might be due to invalid IL or missing references)
		//IL_0268: Unknown result type (might be due to invalid IL or missing references)
		//IL_026a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0286: Unknown result type (might be due to invalid IL or missing references)
		Vector2 wall = default(Vector2);
		float most = 0f;
		Shape[] shapes = Shapes;
		foreach (Shape val in shapes)
		{
			Wall(KeepStyleDoorSoup.Read(catalog, catalog.GetPair(family, index, (int)best, (int)val).lod0GeometryId), ref wall, ref most);
		}
		shapes = Shapes;
		foreach (Shape val2 in shapes)
		{
			VPIGGeometryPair pair = catalog.GetPair(family, index, (int)best, (int)val2);
			adapted.Add(set.GetSubSet((int)best, (int)val2));
			VPIGGeometryGPU val3 = catalog.Geometry(pair.lod0GeometryId);
			Vector2 wall2 = wall;
			float most2 = 0f;
			List<VPIGVertex> piece = KeepStyleDoorSoup.Read(catalog, pair.lod0GeometryId);
			Wall(piece, ref wall2, ref most2);
			int id;
			List<VPIGVertex> list = Glass(catalog, set, best, val2, out id);
			if (list.Count > 0 && !street.ContainsKey(id) && Trim(piece, list, out var result))
			{
				street.Add(id, KeepStyleDoorSoup.Add(catalog, result, catalog.Geometry(id).weatherBrick));
			}
			List<Vector3> thresholds = known ? NoneThresholds : Thresholds(set.GetSubSetOrNull((int)best, (int)val2));
			if (!street.ContainsKey(pair.lod0GeometryId) && Adapt(piece, list, known, wall2, default(Vector2), 1f, thresholds, out var result2))
			{
				int num = KeepStyleDoorSoup.Add(catalog, result2, (uint)(catalog.weatherBrickGeometries.Count + 1));
				catalog.weatherBrickGeometries.Add(num);
				val3 = catalog.Geometry(num);
				street.Add(pair.lod0GeometryId, num);
			}
			
			if (pair.lod1GeometryId == pair.lod0GeometryId || street.ContainsKey(pair.lod1GeometryId))
			{
				continue;
			}
			Vector2Int value3 = default(Vector2Int);
			int num2;
			float num3;
			if ((UnityEngine.Object)(object)pair.lod1ResolvedMaterial == (UnityEngine.Object)(object)assets.lod1Atlas)
			{
				num2 = (Far.Invoke(catalog).TryGetValue(set.material, out value3) ? 1 : 0);
				if (num2 != 0)
				{
					num3 = 0.125f;
					goto IL_0227;
				}
			}
			else
			{
				num2 = 0;
			}
			num3 = 1f;
			goto IL_0227;
			IL_0227:
			float num4 = num3;
			Vector2 origin = ((num2 != 0) ? new Vector2((float)value3.x * num4, (float)value3.y * num4) : default(Vector2));
			if (Adapt(KeepStyleDoorSoup.Read(catalog, pair.lod1GeometryId), None, known, wall2, origin, num4, thresholds, out var result3))
			{
				street.Add(pair.lod1GeometryId, KeepStyleDoorSoup.Add(catalog, result3, val3.weatherBrick));
			}
		}
	}

	public static void Dress(VPIGCatalog catalog, VPIGLotRecord record,
		Func<VPIGBlockRecord, int> allowedDirections, Func<VPIGBlockRecord, GameObject> prefabForBlock,
		bool useGeometry, Action<VPIGBlockRecord, int, int, int> faceResult,
		out int detectedFaces, out int preservedFaces, out int coveredFaces)
	{
		//IL_004f: Unknown result type (might be due to invalid IL or missing references)
		//IL_007e: Unknown result type (might be due to invalid IL or missing references)
		float num = KeepStyleDoorSoup.Ground(record);
		detectedFaces = preservedFaces = coveredFaces = 0;
		foreach (VPIGBlockRecord block in record.blocks)
		{
			if (!(block.objectToWorld.m13 > num + 1f))
			{
				int mask = allowedDirections?.Invoke(block) ?? 0;
				GameObject prefab = mask != 0 ? prefabForBlock?.Invoke(block) : null;
				if (mask != 0 && prefab != null)
				{
					int directed = Directional(catalog, block.lod0GeometryId, !useGeometry, prefab, mask,
						default(Vector2), 1f, out int found, out int kept, out int covered);
					detectedFaces += found;
					preservedFaces += kept;
					coveredFaces += covered;
					faceResult?.Invoke(block, found, kept, covered);
					block.lod0GeometryId = directed;
					block.lod0VertexCount = (int)catalog.Geometry(directed).vertexCount;
					if (street.TryGetValue(block.lod1GeometryId, out int far))
					{
						block.lod1GeometryId = far;
						block.lod1VertexCount = (int)catalog.Geometry(far).vertexCount;
					}
				}
				else if (street.TryGetValue(block.lod0GeometryId, out var value))
				{
					block.lod0GeometryId = value;
					block.lod0VertexCount = (int)catalog.Geometry(value).vertexCount;
				}
				if (street.TryGetValue(block.lod1GeometryId, out var value2))
				{
					block.lod1GeometryId = value2;
					block.lod1VertexCount = (int)catalog.Geometry(value2).vertexCount;
				}
			}
		}
	}

	public static bool OnBalcony(GameObject block, PropUnit prop)
	{
		if (prop.position.y < 1.7f)
		{
			return adapted.Contains(block);
		}
		return false;
	}

	internal static List<VPIGVertex> Glass(VPIGCatalog catalog, Set set, byte row, Shape shape, out int id)
	{
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_000c: Expected I4, but got Unknown
		id = -1;
		GameObject subSetOrNull = set.GetSubSetOrNull((int)row, (int)shape);
		SGBlockExtras val = (((UnityEngine.Object)(object)subSetOrNull == (UnityEngine.Object)null) ? null : subSetOrNull.GetComponent<SGBlockExtras>());
		if (!((UnityEngine.Object)(object)val != (UnityEngine.Object)null) || !((UnityEngine.Object)(object)val.glass != (UnityEngine.Object)null) || !catalog.TryGetGeometryId(val.glass, out id))
		{
			return None;
		}
		return KeepStyleDoorSoup.Read(catalog, id);
	}

	internal static bool Trim(List<VPIGVertex> piece, List<VPIGVertex> glass, out List<VPIGVertex> result)
	{
		//IL_0068: Unknown result type (might be due to invalid IL or missing references)
		//IL_006d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0076: Unknown result type (might be due to invalid IL or missing references)
		//IL_007b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0084: Unknown result type (might be due to invalid IL or missing references)
		//IL_0089: Unknown result type (might be due to invalid IL or missing references)
		bool[] array = Balconies(piece, glass);
		result = new List<VPIGVertex>(glass.Count);
		for (int i = 0; i < glass.Count; i += 3)
		{
			if (!array[(piece.Count + i) / 3])
			{
				result.AddRange(glass.GetRange(i, 3));
			}
		}
		bool result2 = result.Count < glass.Count;
		if (result.Count == 0)
		{
			result.AddRange((IEnumerable<VPIGVertex>)(object)new VPIGVertex[3]
			{
				glass[0],
				glass[0],
				glass[0]
			});
		}
		return result2;
	}

	internal static float Changes(List<VPIGVertex> piece, List<VPIGVertex> glass, bool known, List<Vector3> thresholds)
	{
		//IL_0020: Unknown result type (might be due to invalid IL or missing references)
		//IL_0026: Unknown result type (might be due to invalid IL or missing references)
		bool[] array = Balconies(piece, glass);
		float num = 0f;
		for (int i = 0; i < piece.Count; i += 3)
		{
			if (array[i / 3] || (known ? Door(piece, i, default(Vector2), 1f) : DoorWithThreshold(piece, i, default(Vector2), 1f, thresholds)))
			{
				num += KeepStyleDoorSoup.Area(piece, i);
			}
		}
		for (int j = 0; j < glass.Count; j += 3)
		{
			num += (array[(piece.Count + j) / 3] ? KeepStyleDoorSoup.Area(glass, j) : 0f);
		}
		return num;
	}

	internal static bool Adapt(List<VPIGVertex> piece, List<VPIGVertex> glass, bool known, Vector2 wall, Vector2 origin, float scale, List<Vector3> thresholds, out List<VPIGVertex> result, int preservedDirections = 0)
	{
		//IL_003c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0049: Unknown result type (might be due to invalid IL or missing references)
		//IL_004a: Unknown result type (might be due to invalid IL or missing references)
		bool[] array = Balconies(piece, glass);
		result = new List<VPIGVertex>(piece.Count);
		bool result2 = false;
		for (int i = 0; i < piece.Count; i += 3)
		{
			if (array[i / 3])
			{
				result2 = true;
				continue;
			}
			result.AddRange(piece.GetRange(i, 3));
			if ((known ? Door(piece, i, origin, scale) : DoorWithThreshold(piece, i, origin, scale, thresholds)) &&
				(preservedDirections & DirectionMask(piece[i].normal)) == 0)
			{
				Fill(piece, i, wall, origin, scale, result);
				result2 = true;
			}
		}
		return result2;
	}

	internal static int Directional(VPIGCatalog catalog, int geometryId, bool known, GameObject prefab,
		int preservedDirections, Vector2 origin, float scale, out int detectedFaces, out int preservedFaces, out int coveredFaces)
	{
		detectedFaces = preservedFaces = coveredFaces = 0;
		if (catalog == null || prefab == null || geometryId < 0 || preservedDirections == 0) return geometryId;
		string key = geometryId + ":" + preservedDirections + ":" + prefab.GetInstanceID() + ":" + (known ? "k" : "g") + ":" + origin.x + ":" + origin.y + ":" + scale;
		List<VPIGVertex> piece = KeepStyleDoorSoup.Read(catalog, geometryId);
		List<Vector3> thresholds = known ? NoneThresholds : Thresholds(prefab);
		for (int i = 0; i + 2 < piece.Count; i += 3)
		{
			bool isDoor = known ? Door(piece, i, origin, scale) : DoorWithThreshold(piece, i, origin, scale, thresholds);
			if (!isDoor) continue;
			detectedFaces++;
			if ((preservedDirections & DirectionMask(piece[i].normal)) != 0) preservedFaces++;
			else coveredFaces++;
		}
		if (directional.TryGetValue(key, out int cached)) return cached;
		if (coveredFaces == 0)
		{
			directional[key] = geometryId;
			return geometryId;
		}
		Vector2 wall = default;
		float most = 0f;
		Wall(piece, ref wall, ref most);
		if (!Adapt(piece, None, known, wall, origin, scale, thresholds, out List<VPIGVertex> adaptedPiece, preservedDirections))
		{
			directional[key] = geometryId;
			return geometryId;
		}
		int result = KeepStyleDoorSoup.Add(catalog, adaptedPiece, catalog.Geometry(geometryId).weatherBrick);
		directional[key] = result;
		return result;
	}

	private static int DirectionMask(Vector3 direction)
	{
		Vector3[] sides = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
		int best = 0;
		float alignment = Vector3.Dot(direction, sides[0]);
		for (int i = 1; i < sides.Length; i++)
		{
			float current = Vector3.Dot(direction, sides[i]);
			if (current <= alignment) continue;
			alignment = current;
			best = i;
		}
		return 1 << best;
	}

	private static bool Door(List<VPIGVertex> piece, int i, Vector2 origin, float scale)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_0015: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_002d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0048: Unknown result type (might be due to invalid IL or missing references)
		//IL_0056: Unknown result type (might be due to invalid IL or missing references)
		//IL_005b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0069: Unknown result type (might be due to invalid IL or missing references)
		//IL_006e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0094: Unknown result type (might be due to invalid IL or missing references)
		//IL_0099: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b8: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00cb: Unknown result type (might be due to invalid IL or missing references)
		//IL_00da: Unknown result type (might be due to invalid IL or missing references)
		//IL_00df: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fb: Unknown result type (might be due to invalid IL or missing references)
		//IL_0100: Unknown result type (might be due to invalid IL or missing references)
		//IL_010e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0113: Unknown result type (might be due to invalid IL or missing references)
		//IL_0122: Unknown result type (might be due to invalid IL or missing references)
		//IL_0127: Unknown result type (might be due to invalid IL or missing references)
		//IL_0138: Unknown result type (might be due to invalid IL or missing references)
		return IsDoorTriangle(piece[i].position, piece[i + 1].position, piece[i + 2].position,
			piece[i].normal, piece[i].uv, piece[i + 1].uv, piece[i + 2].uv, origin, scale);
	}

	internal static bool HasDoor(GameObject prefab, Material previewMaterial = null)
	{
		return HasDoorFacing(prefab, Vector3.zero, previewMaterial);
	}

	internal static bool HasDoorFacing(GameObject prefab, Vector3 desiredDirection, Material previewMaterial = null)
	{
		if (prefab == null) return false;
		DoorDetectionKey key = new DoorDetectionKey(prefab.GetInstanceID(), desiredDirection);
		if (doorDetectionCache.TryGetValue(key, out bool cached)) return cached;
		bool detected = DetectDoorFacing(prefab, desiredDirection, previewMaterial, out _);
		doorDetectionCache[key] = detected;
		return detected;
	}

	internal static void ClearDetectionCache()
	{
		doorDetectionCache.Clear();
		facadeDepthCache.Clear();
	}

	private static bool DetectDoorFacing(GameObject prefab, Vector3 desiredDirection, Material previewMaterial, out string diagnostic)
	{
		bool checkDirection = desiredDirection.sqrMagnitude > 0.001f;
		desiredDirection = desiredDirection.normalized;
		int meshFilters = 0, inspectedTriangles = 0, uvCandidates = 0, geometryCandidates = 0, shapedCandidates = 0;
		int directionCandidates = 0, facadeCandidates = 0, thresholdMatches = 0;
		bool found = false;
		StringBuilder details = new StringBuilder();
		List<KeepStyleMod.DoorDiagnosticView> diagnosticViews = new List<KeepStyleMod.DoorDiagnosticView>();
		List<Vector3> thresholdCentres = Thresholds(prefab);
		bool stairRunFound = false;
		StairRun stairRun = default(StairRun);
		Vector3 stairDirection = desiredDirection;
		StringBuilder stairScanDetails = new StringBuilder();
		string stairScan = string.Empty;
		if (checkDirection)
			stairRunFound = TryFindStairRun(prefab, desiredDirection, out stairRun, out stairScan);
		else
		{
			Vector3[] sides = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
			foreach (Vector3 side in sides)
				if (TryFindStairRun(prefab, side, out stairRun, out stairScan))
				{
					stairRunFound = true;
					stairDirection = side;
					stairScanDetails.Append(stairScan);
					break;
				}
				else stairScanDetails.Append(stairScan);
		}
		if (checkDirection) stairScanDetails.Append(stairScan);
		MeshFilter[] detectionFilters = DetectionMeshFilters(prefab);
		int prefabId = prefab.GetInstanceID();
		if (!facadeDepthCache.TryGetValue(prefabId, out float[] facadeDepths))
		{
			facadeDepths = new float[4];
			for (int i = 0; i < facadeDepths.Length; i++) facadeDepths[i] = float.NaN;
			facadeDepthCache[prefabId] = facadeDepths;
		}
		foreach (MeshFilter filter in detectionFilters)
		{
			Mesh mesh = filter.sharedMesh;
			if (mesh == null) continue;
			meshFilters++;
			Vector3[] vertices = mesh.vertices;
			Vector3[] normals = mesh.normals;
			Vector2[] uv = mesh.uv;
			int[] triangles = mesh.triangles;
			if (vertices == null || normals == null || uv == null || triangles == null ||
				normals.Length < vertices.Length || uv.Length < vertices.Length) continue;
			Matrix4x4 relative = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
			for (int i = 0; i + 2 < triangles.Length; i += 3)
			{
				inspectedTriangles++;
				int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
				if (a < 0 || b < 0 || c < 0 || a >= vertices.Length || b >= vertices.Length || c >= vertices.Length) continue;
				Vector3 p0 = relative.MultiplyPoint3x4(vertices[a]);
				Vector3 p1 = relative.MultiplyPoint3x4(vertices[b]);
				Vector3 p2 = relative.MultiplyPoint3x4(vertices[c]);
				Vector3 normal = GeometricNormal(p0, p1, p2, relative.MultiplyVector(normals[a]));
				bool uvCandidate = IsDoorTriangle(p0, p1, p2, normal, uv[a], uv[b], uv[c], Vector2.zero, 1f);
				float width, height;
				GetDoorDimensions(p0, p1, p2, normal, out width, out height);
				bool shaped = IsDoorShaped(p0, p1, p2, normal);
				bool geometryCandidate = !uvCandidate && shaped && IsGroundDoorGeometry(p0, p1, p2, width, height);
				if (!uvCandidate && !geometryCandidate) continue;
				if (uvCandidate) uvCandidates++;
				else geometryCandidates++;
				string reason;
				if (!shaped) reason = "shape";
				else
				{
					shapedCandidates++;
					float alignment = checkDirection ? Vector3.Dot(normal, desiredDirection) : 1f;
					if (checkDirection && alignment <= 0.9f) reason = "direction";
					else
					{
						directionCandidates++;
						reason = null;
					}
				}
				if (reason != null)
				{
					AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, float.NaN, reason);
					continue;
				}

				int side = DirectionIndex(normal);
				Vector3 facadeDirection = SideDirection(side);
				// A door face is parallel to the facade. Reveal faces are perpendicular to this normal and fail here.
				if (Vector3.Dot(normal, facadeDirection) < 0.9f)
				{
					AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, float.NaN, "facade-normal");
					continue;
				}
				float facadeDepth = facadeDepths[side];
				if (float.IsNaN(facadeDepth))
				{
					if (!TryGetFacadeDepth(prefab, facadeDirection, out facadeDepth))
					{
						facadeDepths[side] = float.PositiveInfinity;
						AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, float.NaN, "no-facade-plane");
						continue;
					}
					facadeDepths[side] = facadeDepth;
				}
				if (float.IsPositiveInfinity(facadeDepth)) continue;
				Vector3 centre = (p0 + p1 + p2) / 3f;
				float planeDistance = Vector3.Dot(centre, facadeDirection) - facadeDepth;
				if (planeDistance > FacadePlaneTolerance || planeDistance < -FacadePlaneTolerance)
				{
					AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, planeDistance, "off-facade-plane");
					continue;
				}
				facadeCandidates++;

				Vector3 across = Vector3.Cross(Vector3.up, normal).normalized;
				diagnosticViews.Add(new KeepStyleMod.DoorDiagnosticView { center = centre, outward = normal, width = width, height = height });
				if (HasBalconyPropOnWall(prefab, facadeDirection, facadeDepth, out string balconyDescription))
				{
					AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, planeDistance,
						"rejected candidate because this section wall contains balcony prop=" + balconyDescription);
					continue;
				}
				float closestDepth = float.PositiveInfinity;
				float closestAcross = float.PositiveInfinity;
				float candidateBottom = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
				float closestVerticalGap = float.PositiveInfinity;
				bool matchedThreshold = false;
				foreach (Vector3 threshold in thresholdCentres)
				{
					Vector3 delta = threshold - centre;
					float depth = Vector3.Dot(delta, normal);
					float lateral = Mathf.Abs(Vector3.Dot(delta, across));
					if (Mathf.Abs(depth) + lateral < Mathf.Abs(closestDepth) + closestAcross)
					{
						closestDepth = depth;
						closestAcross = lateral;
						closestVerticalGap = candidateBottom - threshold.y;
					}
					float verticalGap = candidateBottom - threshold.y;
					if (depth >= -0.05f && depth <= 1.2f && lateral <= 0.45f &&
						verticalGap >= -0.2f && verticalGap <= 0.45f)
					{
						thresholdMatches++;
						found = true;
						matchedThreshold = true;
					AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, planeDistance,
							(geometryCandidate ? "accepted geometry-only" : "accepted uv") + " thresholdDepth=" + depth.ToString("F3") +
							" thresholdLateral=" + lateral.ToString("F3") + " openingBottom=" + candidateBottom.ToString("F3") +
							" thresholdVerticalGap=" + verticalGap.ToString("F3"));
						break;
					}
				}
				if (!matchedThreshold)
				{
					float doorRatio = width > 0f ? height / width : 0f;
					bool strongGroundDoor = geometryCandidate && width <= 1.25f && height >= 1.8f && doorRatio >= 1.8f;
					float lateralLimit = Mathf.Min(0.45f, Mathf.Max(0.2f, width * 0.5f));
					if (strongGroundDoor && closestDepth >= -0.05f && closestDepth <= 0.2f && closestAcross <= lateralLimit &&
						closestVerticalGap >= -0.2f && closestVerticalGap <= 0.45f)
					{
						thresholdMatches++;
						found = true;
						AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, planeDistance,
							"accepted geometry-only near-threshold width=" + width.ToString("F3") + " height=" + height.ToString("F3") +
							" depth=" + closestDepth.ToString("F3") + " lateral=" + closestAcross.ToString("F3") + " lateralLimit=" + lateralLimit.ToString("F3") +
							" openingBottom=" + candidateBottom.ToString("F3") + " thresholdVerticalGap=" + closestVerticalGap.ToString("F3"));
					}
					else
						AppendDoorDiagnostic(details, filter, i / 3, p0, p1, p2, normal, width, height, planeDistance,
							"no-threshold closestDepth=" + closestDepth.ToString("F3") + " closestLateral=" + closestAcross.ToString("F3") +
							" strongGroundDoor=" + strongGroundDoor + " groundLevelOpeningRejected=true lateralLimit=" + lateralLimit.ToString("F3") +
							" openingBottom=" + candidateBottom.ToString("F3") + " closestThresholdVerticalGap=" + closestVerticalGap.ToString("F3"));
				}
			}
		}
		if (!found && stairRunFound && (!checkDirection || Vector3.Dot(stairDirection, desiredDirection) >= 0.9f))
		{
			found = true;
			thresholdMatches++;
			details.Append("stair-run accepted side=").Append(stairDirection.ToString("F3"))
				.Append(" levels=").Append(stairRun.levels)
				.Append(" meanRise=").Append(stairRun.rise.ToString("F3"))
				.Append(" horizontalRun=").Append(stairRun.run.ToString("F3"))
				.Append(" uphillAlignment=").Append(stairRun.alignment.ToString("F2")).AppendLine();
		}
		diagnostic = BuildDoorDiagnostic(prefab, desiredDirection, checkDirection, meshFilters, inspectedTriangles, uvCandidates, geometryCandidates, shapedCandidates, directionCandidates, facadeCandidates, thresholdCentres.Count, thresholdMatches, details);
		if (stairRunFound)
			diagnostic += "stair-run candidate side=" + stairDirection.ToString("F3") + " levels=" + stairRun.levels +
				" meanRise=" + stairRun.rise.ToString("F3") + " horizontalRun=" + stairRun.run.ToString("F3") +
				" uphillAlignment=" + stairRun.alignment.ToString("F2") + Environment.NewLine;
		if (stairScanDetails.Length > 0) diagnostic += stairScanDetails.ToString();
		KeepStyleMod.Instance?.QueueDoorDiagnostic(prefab, previewMaterial, diagnostic, diagnosticViews);
		return found;
	}

	private static bool HasBalconyPropOnWall(GameObject prefab, Vector3 wallDirection, float wallDepth, out string description)
	{
		description = null;
		PropGatherer gatherer = prefab != null ? prefab.GetComponent<PropGatherer>() : null;
		if (gatherer?.props == null) return false;
		foreach (PropUnit prop in gatherer.props)
		{
			if (prop == null || prop.propType != PropType.Balcony) continue;
			float propWallDepth = Vector3.Dot(prop.position, wallDirection);
			float wallOffset = Mathf.Abs(propWallDepth - wallDepth);
			if (wallOffset > BalconyWallPlaneTolerance) continue;
			description = "type=Balcony position=" + prop.position.ToString("F2");
			description += " wall=" + wallDirection.ToString("F0") + " wallOffset=" + wallOffset.ToString("F2");
			return true;
		}
		return false;
	}

	private static bool TryFindStairRun(GameObject prefab, Vector3 outward, out StairRun run, out string scanDetails)
	{
		run = default(StairRun);
		scanDetails = string.Empty;
		if (prefab == null || outward.sqrMagnitude < 0.9f) return false;
		outward.Normalize();
		if (!TryGetFacadeDepth(prefab, outward, out float facadeDepth))
		{
			scanDetails = "stair-run scan side=" + outward.ToString("F3") + " reason=no-facade-plane" + Environment.NewLine;
			return false;
		}
		Vector3 across = Vector3.Cross(Vector3.up, outward).normalized;
		List<StairLevel> levels = new List<StairLevel>();
		foreach (MeshFilter filter in DetectionMeshFilters(prefab))
		{
			Mesh mesh = filter.sharedMesh;
			if (mesh == null) continue;
			Vector3[] vertices = mesh.vertices;
			Vector3[] normals = mesh.normals;
			int[] triangles = mesh.triangles;
			if (vertices == null || normals == null || triangles == null || normals.Length < vertices.Length) continue;
			Matrix4x4 relative = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
			for (int i = 0; i + 2 < triangles.Length; i += 3)
			{
				int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
				if (a < 0 || b < 0 || c < 0 || a >= vertices.Length || b >= vertices.Length || c >= vertices.Length) continue;
				Vector3 p0 = relative.MultiplyPoint3x4(vertices[a]);
				Vector3 p1 = relative.MultiplyPoint3x4(vertices[b]);
				Vector3 p2 = relative.MultiplyPoint3x4(vertices[c]);
				Vector3 normal = GeometricNormal(p0, p1, p2, relative.MultiplyVector(normals[a]));
				float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
				float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
				float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
				if (normal.y < 0.92f || high - low > 0.08f || low < -0.15f || high > 2.8f || area < 0.025f || area > 2.0f) continue;
				Vector3 centre = (p0 + p1 + p2) / 3f;
				float depthFromFacade = Vector3.Dot(centre, outward) - facadeDepth;
				if (depthFromFacade < -0.25f || depthFromFacade > 3.5f) continue;
				StairLevel level = null;
				foreach (StairLevel existing in levels)
					if (Mathf.Abs(existing.y - centre.y) <= 0.06f)
					{
						level = existing;
						break;
					}
				if (level == null)
				{
					level = new StairLevel { y = centre.y };
					levels.Add(level);
				}
				level.sum += centre;
				level.count++;
			}
		}
		if (levels.Count < 3)
		{
			scanDetails = "stair-run scan side=" + outward.ToString("F3") + " horizontalLevels=" + levels.Count +
				" reason=need-at-least-three" + Environment.NewLine;
			return false;
		}
		levels.Sort((left, right) => left.y.CompareTo(right.y));
		StringBuilder levelList = new StringBuilder();
		foreach (StairLevel level in levels)
		{
			if (levelList.Length > 0) levelList.Append(',');
			Vector3 centre = level.Centre;
			levelList.Append(level.y.ToString("F2")).Append('@')
				.Append(centre.x.ToString("F2")).Append(',').Append(centre.z.ToString("F2"));
		}
		int regularSequences = 0, shortRuns = 0, depthRejected = 0, lateralRejected = 0;
		string lastRegularSequence = "none";
		for (int start = 0; start < levels.Count - 2; start++)
		{
			for (int middle = start + 1; middle < levels.Count - 1; middle++)
			{
				float firstRise = levels[middle].y - levels[start].y;
				if (firstRise < 0.08f || firstRise > 0.55f) continue;
				for (int end = middle + 1; end < levels.Count; end++)
				{
					float secondRise = levels[end].y - levels[middle].y;
					if (secondRise < 0.08f || secondRise > 0.55f ||
						Mathf.Abs(firstRise - secondRise) > Mathf.Max(0.07f, ((firstRise + secondRise) * 0.5f) * 0.4f)) continue;
					regularSequences++;
					Vector3 horizontalTravel = levels[end].Centre - levels[start].Centre;
					horizontalTravel.y = 0f;
					float horizontalRun = horizontalTravel.magnitude;
					float uphillAlignment = Vector3.Dot(horizontalTravel.normalized, -outward);
					float topDepth = Vector3.Dot(levels[end].Centre, outward) - facadeDepth;
					float lateral = Mathf.Abs(Vector3.Dot(levels[end].Centre, across));
					lastRegularSequence = "startY=" + levels[start].y.ToString("F2") + " middleY=" + levels[middle].y.ToString("F2") +
						" endY=" + levels[end].y.ToString("F2") + " rise1=" + firstRise.ToString("F2") + " rise2=" + secondRise.ToString("F2") +
						" run=" + horizontalRun.ToString("F2") + " uphillAlignment=" + uphillAlignment.ToString("F2") +
						" topDepth=" + topDepth.ToString("F2") + " lateral=" + lateral.ToString("F2");
					if (horizontalRun < 0.4f) { shortRuns++; continue; }
					if (topDepth < -0.25f || topDepth > 1.5f) { depthRejected++; continue; }
					if (lateral > 2.5f) { lateralRejected++; continue; }
					float meanRise = (firstRise + secondRise) * 0.5f;
					run = new StairRun(3, meanRise, horizontalRun, uphillAlignment);
					scanDetails = "stair-run scan side=" + outward.ToString("F3") + " horizontalLevels=" + levels.Count +
						" levelYxZ=[" + levelList + "] result=matched" + Environment.NewLine;
					return true;
				}
			}
		}
		scanDetails = "stair-run scan side=" + outward.ToString("F3") + " horizontalLevels=" + levels.Count +
			" levelYxZ=[" + levelList + "] result=no-regular-uphill-run regularSequences=" + regularSequences +
			" shortRunRejected=" + shortRuns +
			" topDepthRejected=" + depthRejected + " lateralRejected=" + lateralRejected +
			" lastRegularSequence=[" + lastRegularSequence + "]" + Environment.NewLine;
		return false;
	}

	private static string BuildDoorDiagnostic(GameObject prefab, Vector3 direction, bool checkDirection, int meshFilters, int triangles, int uv, int geometry, int shaped, int directionPassed, int facade, int thresholds, int matched, StringBuilder details)
	{
		return "detector prefab=" + prefab.name + " source=Set-subset-prefab LOD0" +
			" direction=" + (checkDirection ? direction.ToString("F3") : "any") +
			" meshFilters=" + meshFilters + " triangles=" + triangles + " thresholdSurfaces=" + thresholds +
			" uvCandidates=" + uv + " geometryOnlyCandidates=" + geometry + " shaped=" + shaped + " directionPassed=" + directionPassed +
			" facadePlanePassed=" + facade + " thresholdMatched=" + matched + Environment.NewLine + details;
	}

	private static void AppendDoorDiagnostic(StringBuilder details, MeshFilter filter, int triangle, Vector3 p0, Vector3 p1, Vector3 p2,
		Vector3 normal, float width, float height, float planeDistance, string reason)
	{
		if (details.Length > 8000) return;
		Vector3 centre = (p0 + p1 + p2) / 3f;
		details.Append("candidate mesh=").Append(filter.name).Append(" tri=").Append(triangle)
			.Append(" center=").Append(centre.ToString("F3"))
			.Append(" width=").Append(width.ToString("F3"))
			.Append(" height=").Append(height.ToString("F3"))
			.Append(" ratio=").Append(width > 0f ? (height / width).ToString("F2") : "inf")
			.Append(" normal=").Append(normal.ToString("F3"))
			.Append(" planeDelta=").Append(planeDistance.ToString("F3"))
			.Append(" result=").Append(reason).AppendLine();
	}

	private static void GetDoorDimensions(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal, out float width, out float height)
	{
		Vector3 across = Vector3.Cross(Vector3.up, normal).normalized;
		float a0 = Vector3.Dot(p0, across), a1 = Vector3.Dot(p1, across), a2 = Vector3.Dot(p2, across);
		width = Mathf.Max(a0, Mathf.Max(a1, a2)) - Mathf.Min(a0, Mathf.Min(a1, a2));
		float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
		float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
		height = high - low;
	}

	private static bool IsDoorShaped(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal)
	{
		if (Mathf.Abs(normal.y) > 0.15f || Mathf.Max(Mathf.Abs(normal.x), Mathf.Abs(normal.z)) < 0.9f) return false;
		Vector3 across = Vector3.Cross(Vector3.up, normal).normalized;
		float a0 = Vector3.Dot(p0, across), a1 = Vector3.Dot(p1, across), a2 = Vector3.Dot(p2, across);
		float width = Mathf.Max(a0, Mathf.Max(a1, a2)) - Mathf.Min(a0, Mathf.Min(a1, a2));
		float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
		float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
		float height = high - low;
		return width >= MinimumDoorWidth && height >= MinimumDoorHeight && height / width >= MinimumDoorHeightWidthRatio;
	}

	private static bool IsGroundDoorGeometry(Vector3 p0, Vector3 p1, Vector3 p2, float width, float height)
	{
		float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
		float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
		return low <= 0.75f && high >= MinimumDoorHeight && high <= 2.8f && width <= 2f && height / width >= MinimumDoorHeightWidthRatio;
	}

	private static Vector3 GeometricNormal(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 fallback)
	{
		Vector3 normal = Vector3.Cross(p1 - p0, p2 - p0);
		if (normal.sqrMagnitude < 0.000001f) return fallback.normalized;
		normal.Normalize();
		if (fallback.sqrMagnitude > 0.000001f && Vector3.Dot(normal, fallback) < 0f) normal = -normal;
		return normal;
	}

	private static bool TryGetFacadeDepth(GameObject prefab, Vector3 direction, out float facadeDepth)
	{
		Dictionary<int, float> planeArea = new Dictionary<int, float>();
		Dictionary<int, float> planeDepthSum = new Dictionary<int, float>();
		foreach (MeshFilter filter in DetectionMeshFilters(prefab))
		{
			Mesh mesh = filter.sharedMesh;
			if (mesh == null) continue;
			Vector3[] vertices = mesh.vertices;
			Vector3[] normals = mesh.normals;
			int[] triangles = mesh.triangles;
			if (vertices == null || normals == null || triangles == null || normals.Length < vertices.Length) continue;
			Matrix4x4 relative = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
			for (int i = 0; i + 2 < triangles.Length; i += 3)
			{
				int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
				if (a < 0 || b < 0 || c < 0 || a >= vertices.Length || b >= vertices.Length || c >= vertices.Length) continue;
				Vector3 p0 = relative.MultiplyPoint3x4(vertices[a]);
				Vector3 p1 = relative.MultiplyPoint3x4(vertices[b]);
				Vector3 p2 = relative.MultiplyPoint3x4(vertices[c]);
				Vector3 normal = GeometricNormal(p0, p1, p2, relative.MultiplyVector(normals[a]));
				float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
				float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
				if (Mathf.Abs(normal.y) > 0.15f || Vector3.Dot(normal, direction) < 0.9f || high < 0.4f || low > 2.8f) continue;
				float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
				if (area < 0.025f) continue;
				float depth = Vector3.Dot((p0 + p1 + p2) / 3f, direction);
				int bin = Mathf.RoundToInt(depth * 10f);
				planeArea.TryGetValue(bin, out float totalArea);
				planeArea[bin] = totalArea + area;
				planeDepthSum.TryGetValue(bin, out float totalDepth);
				planeDepthSum[bin] = totalDepth + depth * area;
			}
		}
		int bestBin = 0;
		float bestArea = 0f;
		foreach (KeyValuePair<int, float> plane in planeArea)
		{
			if (plane.Value <= bestArea) continue;
			bestArea = plane.Value;
			bestBin = plane.Key;
		}
		if (bestArea <= 0f)
		{
			facadeDepth = 0f;
			return false;
		}
		facadeDepth = planeDepthSum[bestBin] / bestArea;
		return true;
	}

	private static Vector3 SideDirection(int side)
	{
		switch (side)
		{
			case 0: return Vector3.right;
			case 1: return Vector3.forward;
			case 2: return Vector3.left;
			default: return Vector3.back;
		}
	}

	private static int DirectionIndex(Vector3 direction)
	{
		Vector3[] sides = { Vector3.right, Vector3.forward, Vector3.left, Vector3.back };
		int best = 0;
		float alignment = Vector3.Dot(direction, sides[0]);
		for (int i = 1; i < sides.Length; i++)
		{
			float current = Vector3.Dot(direction, sides[i]);
			if (current <= alignment) continue;
			alignment = current;
			best = i;
		}
		return best;
	}

	private static bool IsDoorTriangle(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal,
		Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 origin, float scale)
	{
		float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
		float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
		if (low > 0.7f || high < 0.9f || Mathf.Abs(normal.y) > 0.3f) return false;
		float u = ((uv0.x + uv1.x + uv2.x) / 3f - origin.x) / scale;
		float v = ((uv0.y + uv1.y + uv2.y) / 3f - origin.y) / scale;
		return u - Mathf.Floor(u) >= 0.5f && v - Mathf.Floor(v) <= 0.5f;
	}

	private static List<Vector3> Thresholds(GameObject prefab)
	{
		List<Vector3> result = new List<Vector3>();
		if (prefab == null) return result;
		foreach (MeshFilter filter in DetectionMeshFilters(prefab))
		{
			Mesh mesh = filter.sharedMesh;
			if (mesh == null) continue;
			Vector3[] vertices = mesh.vertices;
			Vector3[] normals = mesh.normals;
			int[] triangles = mesh.triangles;
			if (vertices == null || normals == null || triangles == null || normals.Length < vertices.Length) continue;
			Matrix4x4 relative = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
			for (int i = 0; i + 2 < triangles.Length; i += 3)
			{
				int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
				if (a < 0 || b < 0 || c < 0 || a >= vertices.Length || b >= vertices.Length || c >= vertices.Length) continue;
				Vector3 p0 = relative.MultiplyPoint3x4(vertices[a]);
				Vector3 p1 = relative.MultiplyPoint3x4(vertices[b]);
				Vector3 p2 = relative.MultiplyPoint3x4(vertices[c]);
				Vector3 normal = GeometricNormal(p0, p1, p2, relative.MultiplyVector(normals[a]));
				float low = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
				float high = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
				float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
				if (normal.y > 0.9f && high - low <= 0.08f && low >= -0.15f && high <= 0.75f && area >= 0.05f)
					result.Add((p0 + p1 + p2) / 3f);
			}
		}
		return result;
	}

	private static MeshFilter[] DetectionMeshFilters(GameObject prefab)
	{
		if (prefab == null) return Array.Empty<MeshFilter>();
		MeshFilter[] allFilters = prefab.GetComponentsInChildren<MeshFilter>(true);
		LODGroup[] lodGroups = prefab.GetComponentsInChildren<LODGroup>(true);
		if (lodGroups == null || lodGroups.Length == 0) return allFilters;

		HashSet<Renderer> lodRenderers = new HashSet<Renderer>();
		HashSet<Renderer> highestDetailRenderers = new HashSet<Renderer>();
		foreach (LODGroup group in lodGroups)
		{
			if (group == null) continue;
			LOD[] lods = group.GetLODs();
			foreach (LOD lod in lods)
				foreach (Renderer renderer in lod.renderers)
					if (renderer != null) lodRenderers.Add(renderer);
				if (lods.Length > 0)
					foreach (Renderer renderer in lods[0].renderers)
						if (renderer != null) highestDetailRenderers.Add(renderer);
		}

		List<MeshFilter> selected = new List<MeshFilter>();
		foreach (MeshFilter filter in allFilters)
		{
			if (filter == null) continue;
			Renderer renderer = filter.GetComponent<Renderer>();
			if (renderer == null || !lodRenderers.Contains(renderer) || highestDetailRenderers.Contains(renderer))
				selected.Add(filter);
		}
		return selected.ToArray();
	}

	private static bool DoorWithThreshold(List<VPIGVertex> piece, int doorIndex, Vector2 origin, float scale, List<Vector3> thresholds)
	{
		Vector3 p0 = piece[doorIndex].position;
		Vector3 p1 = piece[doorIndex + 1].position;
		Vector3 p2 = piece[doorIndex + 2].position;
		Vector3 outward = piece[doorIndex].normal.normalized;
		if (!IsDoorTriangle(p0, p1, p2, outward, piece[doorIndex].uv, piece[doorIndex + 1].uv,
			piece[doorIndex + 2].uv, origin, scale) || !IsDoorShaped(p0, p1, p2, outward)) return false;
		Vector3 doorCentre = (p0 + p1 + p2) / 3f;
		Vector3 across = Vector3.Cross(Vector3.up, outward).normalized;
		foreach (Vector3 threshold in thresholds)
		{
			Vector3 delta = threshold - doorCentre;
			float depth = Vector3.Dot(delta, outward);
			if (depth >= -0.05f && depth <= 1.2f && Mathf.Abs(Vector3.Dot(delta, across)) <= 0.45f) return true;
		}
		return false;
	}

	private static void Fill(List<VPIGVertex> piece, int start, Vector2 wall, Vector2 origin, float scale, List<VPIGVertex> result)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0003: Unknown result type (might be due to invalid IL or missing references)
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_000b: Unknown result type (might be due to invalid IL or missing references)
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		//IL_002f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0034: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0048: Unknown result type (might be due to invalid IL or missing references)
		//IL_004a: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fb: Unknown result type (might be due to invalid IL or missing references)
		//IL_0100: Unknown result type (might be due to invalid IL or missing references)
		//IL_0108: Unknown result type (might be due to invalid IL or missing references)
		//IL_0119: Unknown result type (might be due to invalid IL or missing references)
		//IL_0128: Unknown result type (might be due to invalid IL or missing references)
		//IL_012d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0060: Unknown result type (might be due to invalid IL or missing references)
		//IL_0071: Unknown result type (might be due to invalid IL or missing references)
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		//IL_0089: Unknown result type (might be due to invalid IL or missing references)
		//IL_0091: Unknown result type (might be due to invalid IL or missing references)
		//IL_0098: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ab: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ca: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00dd: Unknown result type (might be due to invalid IL or missing references)
		//IL_013b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0146: Unknown result type (might be due to invalid IL or missing references)
		//IL_014d: Unknown result type (might be due to invalid IL or missing references)
		//IL_015c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0167: Unknown result type (might be due to invalid IL or missing references)
		//IL_016e: Unknown result type (might be due to invalid IL or missing references)
		//IL_017f: Unknown result type (might be due to invalid IL or missing references)
		//IL_018a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0191: Unknown result type (might be due to invalid IL or missing references)
		//IL_01ce: Unknown result type (might be due to invalid IL or missing references)
		//IL_01d3: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e6: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e8: Unknown result type (might be due to invalid IL or missing references)
		//IL_01f9: Unknown result type (might be due to invalid IL or missing references)
		//IL_0212: Unknown result type (might be due to invalid IL or missing references)
		//IL_0225: Unknown result type (might be due to invalid IL or missing references)
		//IL_0238: Unknown result type (might be due to invalid IL or missing references)
		//IL_024b: Unknown result type (might be due to invalid IL or missing references)
		//IL_025e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0271: Unknown result type (might be due to invalid IL or missing references)
		//IL_0293: Unknown result type (might be due to invalid IL or missing references)
		//IL_0298: Unknown result type (might be due to invalid IL or missing references)
		//IL_02a3: Unknown result type (might be due to invalid IL or missing references)
		//IL_02a7: Unknown result type (might be due to invalid IL or missing references)
		//IL_02aa: Unknown result type (might be due to invalid IL or missing references)
		List<Vector3> list = new List<Vector3>();
		for (int i = 0; i < 3; i++)
		{
			Vector3 position = piece[start + i].position;
			Vector3 position2 = piece[start + (i + 1) % 3].position;
			if (position.y <= 0.9f)
			{
				list.Add(position);
			}
			if (position.y <= 0.9f != position2.y <= 0.9f)
			{
				float num = (0.9f - position.y) / (position2.y - position.y);
				list.Add(new Vector3(position.x + (position2.x - position.x) * num, 0.9f, position.z + (position2.z - position.z) * num));
			}
		}
		Vector3 n = piece[start].normal;
		Vector4 along = new Vector4(0f - n.z, 0f, n.x, 1f);
		for (int j = 1; j + 1 < list.Count; j++)
		{
			result.Add(At(list[0], 0.06f, n));
			result.Add(At(list[j], 0.06f, n));
			result.Add(At(list[j + 1], 0.06f, n));
		}
		Vector3 normal = new Vector3(0f, 1f, 0f);
		for (int k = 0; k < list.Count; k++)
		{
			Vector3 val = list[k];
			Vector3 val2 = list[(k + 1) % list.Count];
			if (val.y > 0.899f && val2.y > 0.899f)
			{
				(Vector3, float)[] array = new(Vector3, float)[6]
				{
					(val, 0f),
					(val, 0.06f),
					(val2, 0.06f),
					(val, 0f),
					(val2, 0.06f),
					(val2, 0f)
				};
				for (int l = 0; l < array.Length; l++)
				{
					var (p, forward) = array[l];
					result.Add(At(p, forward, normal));
				}
			}
		}
		VPIGVertex At(Vector3 val3, float num5, Vector3 val4)
		{
			//IL_000c: Unknown result type (might be due to invalid IL or missing references)
			//IL_001e: Unknown result type (might be due to invalid IL or missing references)
			//IL_0066: Unknown result type (might be due to invalid IL or missing references)
			//IL_0086: Unknown result type (might be due to invalid IL or missing references)
			//IL_009a: Unknown result type (might be due to invalid IL or missing references)
			//IL_00a0: Unknown result type (might be due to invalid IL or missing references)
			//IL_00b4: Unknown result type (might be due to invalid IL or missing references)
			//IL_00b9: Unknown result type (might be due to invalid IL or missing references)
			//IL_00bb: Unknown result type (might be due to invalid IL or missing references)
			//IL_00e8: Unknown result type (might be due to invalid IL or missing references)
			//IL_00ed: Unknown result type (might be due to invalid IL or missing references)
			float num2 = ((0f - n.z) * val3.x + n.x * val3.z + 3f) / 6f;
			float num3 = wall.x + 0.5f * Mathf.Clamp(num2, 0.01f, 0.99f);
			float num4 = wall.y + 0.5f * Mathf.Clamp((val3.y + num5) / 6f, 0.01f, 0.99f);
			return new VPIGVertex(new Vector3(val3.x + n.x * num5, val3.y, val3.z + n.z * num5), val4, along, new Vector2(origin.x + num3 * scale, origin.y + num4 * scale));
		}
	}

	internal static void Wall(List<VPIGVertex> piece, ref Vector2 wall, ref float most)
	{
		//IL_0010: Unknown result type (might be due to invalid IL or missing references)
		//IL_0015: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_001f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0024: Unknown result type (might be due to invalid IL or missing references)
		//IL_0029: Unknown result type (might be due to invalid IL or missing references)
		//IL_002e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0033: Unknown result type (might be due to invalid IL or missing references)
		//IL_0038: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0049: Unknown result type (might be due to invalid IL or missing references)
		//IL_0050: Unknown result type (might be due to invalid IL or missing references)
		//IL_0057: Unknown result type (might be due to invalid IL or missing references)
		//IL_005f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0065: Unknown result type (might be due to invalid IL or missing references)
		//IL_006c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0073: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a7: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ac: Unknown result type (might be due to invalid IL or missing references)
		//IL_00dd: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ea: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fa: Unknown result type (might be due to invalid IL or missing references)
		//IL_0100: Unknown result type (might be due to invalid IL or missing references)
		//IL_0107: Unknown result type (might be due to invalid IL or missing references)
		//IL_01aa: Unknown result type (might be due to invalid IL or missing references)
		//IL_01af: Unknown result type (might be due to invalid IL or missing references)
		float[] array = new float[4];
		for (int i = 0; i < piece.Count; i += 3)
		{
			Vector2 uv = piece[i].uv;
			Vector2 uv2 = piece[i + 1].uv;
			Vector2 uv3 = piece[i + 2].uv;
			float num = KeepStyleDoorSoup.Area(piece, i);
			float num2 = Mathf.Abs((uv2.x - uv.x) * (uv3.y - uv.y) - (uv2.y - uv.y) * (uv3.x - uv.x)) / 2f;
			float num3 = num * 0.25f / 36f;
			if (!(num < 0.2f) && !(Mathf.Abs(piece[i].normal.y) > 0.3f) && !(num2 < num3 * 0.6f) && !(num2 > num3 * 1.6f))
			{
				float num4 = (uv.x + uv2.x + uv3.x) / 3f;
				float num5 = (uv.y + uv2.y + uv3.y) / 3f;
				array[((num4 - Mathf.Floor(num4) >= 0.5f) ? 1 : 0) + ((num5 - Mathf.Floor(num5) >= 0.5f) ? 2 : 0)] += num;
			}
		}
		int[] array2 = new int[3] { 0, 2, 3 };
		foreach (int num6 in array2)
		{
			if (array[num6] > most)
			{
				most = array[num6];
				wall = new Vector2((num6 == 3) ? 0.5f : 0f, (num6 >= 2) ? 0.5f : 0f);
			}
		}
	}

	internal static bool[] Balconies(List<VPIGVertex> walls, List<VPIGVertex> glass)
	{
		//IL_005b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0060: Unknown result type (might be due to invalid IL or missing references)
		//IL_0065: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e2: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e7: Unknown result type (might be due to invalid IL or missing references)
		//IL_0073: Unknown result type (might be due to invalid IL or missing references)
		//IL_0078: Unknown result type (might be due to invalid IL or missing references)
		//IL_0085: Unknown result type (might be due to invalid IL or missing references)
		//IL_008c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0094: Unknown result type (might be due to invalid IL or missing references)
		//IL_009b: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ec: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fa: Unknown result type (might be due to invalid IL or missing references)
		//IL_010c: Unknown result type (might be due to invalid IL or missing references)
		//IL_011e: Unknown result type (might be due to invalid IL or missing references)
		List<VPIGVertex> list = new List<VPIGVertex>(walls);
		list.AddRange(glass);
		int num = list.Count / 3;
		bool[] array = new bool[num];
		List<Vector4> list2 = Facades(list);
		bool[] array2 = new bool[num];
		int[] array3 = new int[num];
		Dictionary<(int, int, int), int> dictionary = new Dictionary<(int, int, int), int>();
		for (int i = 0; i < num; i++)
		{
			array3[i] = i;
			for (int j = 0; j < 3; j++)
			{
				Vector3 position = list[i * 3 + j].position;
				foreach (Vector4 item in list2)
				{
					array2[i] |= position.x * item.x + position.z * item.z > item.w + 0.12f;
				}
			}
			for (int k = 0; k < 3; k++)
			{
				if (!array2[i])
				{
					break;
				}
				Vector3 position2 = list[i * 3 + k].position;
				(int, int, int) key = (Mathf.RoundToInt(position2.x * 200f), Mathf.RoundToInt(position2.y * 200f), Mathf.RoundToInt(position2.z * 200f));
				if (dictionary.TryGetValue(key, out var value))
				{
					array3[Root(array3, i)] = Root(array3, value);
				}
				else
				{
					dictionary.Add(key, i);
				}
			}
		}
		float[] array4 = new float[num];
		float[] array5 = new float[num];
		for (int l = 0; l < num; l++)
		{
			if (array2[l])
			{
				int num2 = Root(array3, l);
				float num3 = High(list, l);
				array4[num2] = Mathf.Max(array4[num2], num3);
				array5[num2] += ((num3 < 0.5f && list[l * 3].normal.y > 0.7f) ? KeepStyleDoorSoup.Area(list, l * 3) : 0f);
			}
		}
		for (int m = 0; m < num; m++)
		{
			if (array2[m])
			{
				int num4 = Root(array3, m);
				array[m] = array4[num4] <= 1.7f || (array5[num4] > 0.5f && High(list, m) <= 1.7f);
			}
		}
		return array;
	}

	private static float High(List<VPIGVertex> piece, int triangle)
	{
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_000b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0019: Unknown result type (might be due to invalid IL or missing references)
		//IL_001e: Unknown result type (might be due to invalid IL or missing references)
		//IL_002c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0031: Unknown result type (might be due to invalid IL or missing references)
		int num = triangle * 3;
		return Mathf.Max(piece[num].position.y, Mathf.Max(piece[num + 1].position.y, piece[num + 2].position.y));
	}

	private static int Root(int[] parent, int i)
	{
		while (parent[i] != i)
		{
			parent[i] = parent[parent[i]];
			i = parent[i];
		}
		return i;
	}

	internal static List<Vector4> Facades(List<VPIGVertex> piece)
	{
		//IL_0050: Unknown result type (might be due to invalid IL or missing references)
		//IL_0055: Unknown result type (might be due to invalid IL or missing references)
		//IL_005a: Unknown result type (might be due to invalid IL or missing references)
		//IL_005f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0064: Unknown result type (might be due to invalid IL or missing references)
		//IL_0069: Unknown result type (might be due to invalid IL or missing references)
		//IL_006b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0077: Unknown result type (might be due to invalid IL or missing references)
		//IL_007c: Unknown result type (might be due to invalid IL or missing references)
		//IL_008b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0090: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b7: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00cb: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ea: Unknown result type (might be due to invalid IL or missing references)
		//IL_010d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0116: Unknown result type (might be due to invalid IL or missing references)
		//IL_019a: Unknown result type (might be due to invalid IL or missing references)
		List<Vector4> list = new List<Vector4>();
		for (int i = 0; i < 8; i++)
		{
			float num = Mathf.Cos((float)i * (float)Math.PI / 4f);
			float num2 = Mathf.Sin((float)i * (float)Math.PI / 4f);
			float[] array = new float[100];
			float num3 = 0f;
			for (int j = 0; j < piece.Count; j += 3)
			{
				Vector3 position = piece[j].position;
				Vector3 normal = piece[j].normal;
				float num4 = Mathf.Min(position.y, Mathf.Min(piece[j + 1].position.y, piece[j + 2].position.y));
				float num5 = Mathf.Max(position.y, Mathf.Max(piece[j + 1].position.y, piece[j + 2].position.y));
				if (!(normal.x * num + normal.z * num2 < 0.96f) && !(num5 < 1.7f) && !(num4 > 2.6f))
				{
					int num6 = Mathf.RoundToInt((position.x * num + position.z * num2) * 20f);
					if (num6 >= 0 && num6 < array.Length)
					{
						array[num6] += KeepStyleDoorSoup.Area(piece, j);
						num3 = Mathf.Max(num3, array[num6]);
					}
				}
			}
			int num7 = array.Length - 1;
			while (num7 >= ((i % 2 == 0) ? 40 : 24) && num3 > 1.5f)
			{
				if (array[num7] >= num3 * 0.25f)
				{
					list.Add(new Vector4(num, 0f, num2, (float)num7 / 20f));
					break;
				}
				num7--;
			}
		}
		return list;
	}

	static KeepStyleDoorWindows()
	{
		Shapes = new Shape[] { (Shape)0, (Shape)1, (Shape)2, (Shape)3 };
		street = new Dictionary<int, int>();
		rows = new Dictionary<Set, byte[]>();
		adapted = new HashSet<GameObject>();
		None = new List<VPIGVertex>();
	}
}
}
