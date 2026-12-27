using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KeepStyle
{

internal static class KeepStyleDoorSoup
{
	public static readonly AccessTools.FieldRef<VPIGCatalog, List<VPIGVertex>> Vertices = AccessTools.FieldRefAccess<VPIGCatalog, List<VPIGVertex>>("vertices");

	public static readonly AccessTools.FieldRef<VPIGCatalog, List<VPIGGeometryGPU>> Geometries = AccessTools.FieldRefAccess<VPIGCatalog, List<VPIGGeometryGPU>>("geometries");

	public static List<VPIGVertex> Read(VPIGCatalog catalog, int id)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		VPIGGeometryGPU val = catalog.Geometry(id);
		return Vertices.Invoke(catalog).GetRange((int)val.vertexStart, (int)val.vertexCount);
	}

	public static int Add(VPIGCatalog catalog, List<VPIGVertex> piece, uint brick)
	{
		//IL_001c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0021: Unknown result type (might be due to invalid IL or missing references)
		//IL_0026: Unknown result type (might be due to invalid IL or missing references)
		//IL_0027: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_0038: Unknown result type (might be due to invalid IL or missing references)
		//IL_003d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0042: Unknown result type (might be due to invalid IL or missing references)
		//IL_0044: Unknown result type (might be due to invalid IL or missing references)
		//IL_004a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0056: Unknown result type (might be due to invalid IL or missing references)
		//IL_005c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0068: Unknown result type (might be due to invalid IL or missing references)
		//IL_006e: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_007f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0080: Unknown result type (might be due to invalid IL or missing references)
		//IL_0086: Unknown result type (might be due to invalid IL or missing references)
		//IL_0092: Unknown result type (might be due to invalid IL or missing references)
		//IL_0098: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00aa: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bb: Unknown result type (might be due to invalid IL or missing references)
		//IL_00db: Unknown result type (might be due to invalid IL or missing references)
		//IL_0114: Unknown result type (might be due to invalid IL or missing references)
		//IL_011a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0127: Unknown result type (might be due to invalid IL or missing references)
		//IL_012d: Unknown result type (might be due to invalid IL or missing references)
		//IL_013a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0140: Unknown result type (might be due to invalid IL or missing references)
		//IL_0152: Unknown result type (might be due to invalid IL or missing references)
		//IL_0157: Unknown result type (might be due to invalid IL or missing references)
		//IL_015e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0164: Unknown result type (might be due to invalid IL or missing references)
		//IL_0171: Unknown result type (might be due to invalid IL or missing references)
		//IL_0177: Unknown result type (might be due to invalid IL or missing references)
		//IL_0184: Unknown result type (might be due to invalid IL or missing references)
		//IL_018a: Unknown result type (might be due to invalid IL or missing references)
		//IL_019c: Unknown result type (might be due to invalid IL or missing references)
		//IL_01a1: Unknown result type (might be due to invalid IL or missing references)
		//IL_01a6: Unknown result type (might be due to invalid IL or missing references)
		List<VPIGVertex> list = Vertices.Invoke(catalog);
		List<VPIGGeometryGPU> list2 = Geometries.Invoke(catalog);
		Vector3 val = piece[0].position;
		Vector3 val2 = val;
		foreach (VPIGVertex item in piece)
		{
			Vector3 position = item.position;
			val = new Vector3(Mathf.Min(val.x, position.x), Mathf.Min(val.y, position.y), Mathf.Min(val.z, position.z));
			val2 = new Vector3(Mathf.Max(val2.x, position.x), Mathf.Max(val2.y, position.y), Mathf.Max(val2.z, position.z));
		}
		list2.Add(new VPIGGeometryGPU
		{
			vertexStart = (uint)list.Count,
			vertexCount = (uint)piece.Count,
			triangleCount = (uint)piece.Count / 3u,
			weatherBrick = brick,
			boundsCenter = new Vector4((val.x + val2.x) / 2f, (val.y + val2.y) / 2f, (val.z + val2.z) / 2f, 0f),
			boundsExtents = new Vector4((val2.x - val.x) / 2f, (val2.y - val.y) / 2f, (val2.z - val.z) / 2f, 0f)
		});
		list.AddRange(piece);
		return list2.Count - 1;
	}

	public static void Append(VPIGLotRecord record, VPIGCatalog catalog, int id, int material, Matrix4x4 place, bool nearOnly)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Unknown result type (might be due to invalid IL or missing references)
		//IL_0018: Unknown result type (might be due to invalid IL or missing references)
		//IL_001f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0026: Unknown result type (might be due to invalid IL or missing references)
		//IL_002d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0034: Unknown result type (might be due to invalid IL or missing references)
		//IL_003b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0042: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0045: Unknown result type (might be due to invalid IL or missing references)
		//IL_004a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0057: Expected O, but got Unknown
		int vertexCount = (int)catalog.Geometry(id).vertexCount;
		record.blocks.Add(new VPIGBlockRecord
		{
			lod0GeometryId = id,
			lod1GeometryId = id,
			lod0MaterialGroup = material,
			lod1MaterialGroup = material,
			lod0VertexCount = vertexCount,
			lod1VertexCount = vertexCount,
			objectToWorld = place,
			lod0Only = nearOnly
		});
	}

	public static VPIGBlockRecord At(VPIGLotRecord record, Vector3 tile)
	{
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_0008: Unknown result type (might be due to invalid IL or missing references)
		float ground = Ground(record);
		return record.blocks.Find(delegate(VPIGBlockRecord block)
		{
			float num = block.objectToWorld.m03 - tile.x;
			float num2 = block.objectToWorld.m23 - tile.z;
			return block.objectToWorld.m13 < ground + 1f && num * num + num2 * num2 < 1f;
		});
	}

	public static Vector3 Local(VPIGBlockRecord block, Vector3 v)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_000d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0022: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_0030: Unknown result type (might be due to invalid IL or missing references)
		//IL_0036: Unknown result type (might be due to invalid IL or missing references)
		//IL_003d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_004b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0051: Unknown result type (might be due to invalid IL or missing references)
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		//IL_005f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0066: Unknown result type (might be due to invalid IL or missing references)
		//IL_006c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0074: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0082: Unknown result type (might be due to invalid IL or missing references)
		Matrix4x4 objectToWorld = block.objectToWorld;
		return new Vector3(objectToWorld.m00 * v.x + objectToWorld.m10 * v.y + objectToWorld.m20 * v.z, objectToWorld.m01 * v.x + objectToWorld.m11 * v.y + objectToWorld.m21 * v.z, objectToWorld.m02 * v.x + objectToWorld.m12 * v.y + objectToWorld.m22 * v.z);
	}

	public static float Ground(VPIGLotRecord record)
	{
		float num = float.MaxValue;
		foreach (VPIGBlockRecord block in record.blocks)
		{
			num = Mathf.Min(num, block.objectToWorld.m13);
		}
		return num;
	}

	public static float Area(List<VPIGVertex> piece, int i)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_000c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0011: Unknown result type (might be due to invalid IL or missing references)
		//IL_0016: Unknown result type (might be due to invalid IL or missing references)
		//IL_001f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0024: Unknown result type (might be due to invalid IL or missing references)
		//IL_0029: Unknown result type (might be due to invalid IL or missing references)
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0030: Unknown result type (might be due to invalid IL or missing references)
		//IL_0038: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		//IL_004b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0054: Unknown result type (might be due to invalid IL or missing references)
		//IL_005a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0063: Unknown result type (might be due to invalid IL or missing references)
		//IL_0069: Unknown result type (might be due to invalid IL or missing references)
		//IL_0072: Unknown result type (might be due to invalid IL or missing references)
		//IL_0078: Unknown result type (might be due to invalid IL or missing references)
		Vector3 position = piece[i].position;
		Vector3 position2 = piece[i + 1].position;
		Vector3 position3 = piece[i + 2].position;
		float num = position2.x - position.x;
		float num2 = position2.y - position.y;
		float num3 = position2.z - position.z;
		float num4 = position3.x - position.x;
		float num5 = position3.y - position.y;
		float num6 = position3.z - position.z;
		float num7 = num2 * num6 - num3 * num5;
		float num8 = num3 * num4 - num * num6;
		float num9 = num * num5 - num2 * num4;
		return Mathf.Sqrt(num7 * num7 + num8 * num8 + num9 * num9) / 2f;
	}

	public static void Quad(List<VPIGVertex> mesh, VPIGVertex a, VPIGVertex b, VPIGVertex c, VPIGVertex d)
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_0008: Unknown result type (might be due to invalid IL or missing references)
		//IL_000d: Unknown result type (might be due to invalid IL or missing references)
		//IL_000e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0022: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_0035: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0044: Unknown result type (might be due to invalid IL or missing references)
		//IL_004d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0053: Unknown result type (might be due to invalid IL or missing references)
		//IL_005c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0062: Unknown result type (might be due to invalid IL or missing references)
		//IL_0090: Unknown result type (might be due to invalid IL or missing references)
		//IL_0092: Unknown result type (might be due to invalid IL or missing references)
		//IL_0093: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ed: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ee: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fd: Unknown result type (might be due to invalid IL or missing references)
		//IL_00fe: Unknown result type (might be due to invalid IL or missing references)
		//IL_0105: Unknown result type (might be due to invalid IL or missing references)
		//IL_0106: Unknown result type (might be due to invalid IL or missing references)
		//IL_010d: Unknown result type (might be due to invalid IL or missing references)
		//IL_010f: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ac: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ad: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bc: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bd: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00cc: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ce: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d6: Unknown result type (might be due to invalid IL or missing references)
		Vector3 position = a.position;
		Vector3 position2 = b.position;
		Vector3 position3 = c.position;
		float num = position2.x - position.x;
		float num2 = position2.y - position.y;
		float num3 = position2.z - position.z;
		float num4 = position3.x - position.x;
        float num6 = position3.z - position.z;
		float num5 = position3.y - position.y;
        Vector3 a2 = new Vector3(num2 * num6 - num3 * num5, num3 * num4 - num * num6, num * num5 - num2 * num4);
        mesh.AddRange((!(Dot(a2, a.normal) > 0f)) ? new VPIGVertex[6] { a, c, b, a, d, c } : new VPIGVertex[6] { a, b, c, a, c, d });
	}

	public static float Dot(Vector3 a, Vector3 b)
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_000d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0013: Unknown result type (might be due to invalid IL or missing references)
		//IL_001b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0021: Unknown result type (might be due to invalid IL or missing references)
		return a.x * b.x + a.y * b.y + a.z * b.z;
	}
}
}
