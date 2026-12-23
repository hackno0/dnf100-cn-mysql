using System;
namespace FreshRoot;
public static class SirocoStory {
 public const uint Quest=12301,Dungeon=100000325,Map=100001118;
 public const ushort Terminal=402;
 public static bool TerminalReport(byte[] body)=>body.Length==74&&BitConverter.ToUInt32(body,0)==Terminal&&BitConverter.ToUInt16(body,4)==ushort.MaxValue&&body[30]==0&&body[68]==7;
}
