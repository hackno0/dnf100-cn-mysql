using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static byte[] GetSecondNotices(CharRow row){
  if(row==null)return Array.Empty<byte>();
  var values=JsonNode.Parse(row.StateJson)?["inform_notice_2nd"] as JsonArray;
  return values==null?Array.Empty<byte>():values.Select(v=>v.GetValue<int>()).Where(v=>v is >=0 and <255).Distinct().Order().Select(v=>(byte)v).ToArray();
 }
 public CharRow MarkSecondNotice(CharRow expected,uint notice){
  if(expected==null||notice>=255)return null;var old=GetSecondNotices(expected);if(old.Contains((byte)notice))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();root["inform_notice_2nd"]=new JsonArray(old.Append((byte)notice).Order().Select(v=>(JsonNode)JsonValue.Create((int)v)).ToArray());
  return CommitCharacterState(expected,root.ToJsonString());
 }
}
public static class InformNoticePackets {
 // Native N426/308C520: U8 count, followed by count U8 notice IDs.
 public static byte[] Second(CharRow row){var ids=CharStore.GetSecondNotices(row);return new[]{checked((byte)ids.Length)}.Concat(ids).ToArray();}
}
