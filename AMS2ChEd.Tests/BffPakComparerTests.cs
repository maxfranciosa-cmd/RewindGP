using System.Collections.Generic;
using System.Linq;
using Ams2ChEd.Business.AMS2.PakPatching;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AMS2ChEd.Tests
{
    [TestClass]
    public class BffPakComparerTests
    {
        private static BffTocEntry Entry(ulong uid, string extension, uint crc, uint pakSize = 100, uint originalSize = 200) =>
            new() { Uid = uid, Extension = extension, Crc = crc, PakSize = pakSize, OriginalSize = originalSize, CompressionType = 1 };

        private static List<BffTocEntry> Original() =>
        [
            Entry(1, "rcf", 0xAAAA),
            Entry(2, "dds", 0xBBBB),
            Entry(3, "xml", 0xCCCC),
        ];

        [TestMethod]
        public void IdenticalPaks_AreOurs()
        {
            Assert.IsTrue(BffPakComparer.DiffersOnlyInRcfEntries(Original(), Original()));
        }

        [TestMethod]
        public void OnlyRcfEntryChanged_IsOurPatch()
        {
            var patched = Original();
            patched[0] = Entry(1, "rcf", 0x1234, pakSize: 150, originalSize: 400);
            patched[1].DataOffset = 9999; // the repacker moves untouched entries; that's not a change

            Assert.IsTrue(BffPakComparer.DiffersOnlyInRcfEntries(Original(), patched));
        }

        [TestMethod]
        public void NonRcfEntryChanged_IsAGameUpdate()
        {
            var updated = Original();
            updated[1] = Entry(2, "dds", 0xDDDD);

            Assert.IsFalse(BffPakComparer.DiffersOnlyInRcfEntries(Original(), updated));
        }

        [TestMethod]
        public void NonRcfEntrySizeChanged_IsAGameUpdate()
        {
            var updated = Original();
            updated[2] = Entry(3, "xml", 0xCCCC, originalSize: 201);

            Assert.IsFalse(BffPakComparer.DiffersOnlyInRcfEntries(Original(), updated));
        }

        [TestMethod]
        public void EntryAddedOrReplaced_IsAGameUpdate()
        {
            var added = Original().Append(Entry(4, "dds", 0xEEEE)).ToList();
            var replaced = Original();
            replaced[2] = Entry(5, "xml", 0xCCCC);

            Assert.IsFalse(BffPakComparer.DiffersOnlyInRcfEntries(Original(), added));
            Assert.IsFalse(BffPakComparer.DiffersOnlyInRcfEntries(Original(), replaced));
        }

        [TestMethod]
        public void UnreadableFiles_AreNotOurs()
        {
            Assert.IsFalse(BffPakComparer.DiffersOnlyInRcfEntries(@"Z:\does\not\exist.bak", @"Z:\does\not\exist.bff"));
        }
    }
}
