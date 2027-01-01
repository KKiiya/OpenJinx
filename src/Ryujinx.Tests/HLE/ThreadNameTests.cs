using NUnit.Framework;
using Ryujinx.Cpu.Jit;
using Ryujinx.HLE.HOS.Kernel.Threading;
using Ryujinx.Memory;
using System.Text;

namespace Ryujinx.Tests.HLE
{
    public class ThreadNameTests
    {
        private const ulong Tls = 0x10000;
        private const ulong ThreadType = 0x11000;
        private const ulong Name = 0x12000;
        private const ulong MappedSize = 0x10000;
        private const ulong Invalid = 0x7000000;

        private MemoryBlock _ram;
        private MemoryManager _memory;
        private int _invalidReads;

        [SetUp]
        public void SetUp()
        {
            _invalidReads = 0;
            _ram = new MemoryBlock(MappedSize);
            _memory = new MemoryManager(_ram, 1ul << 32, _ =>
            {
                _invalidReads++;

                return true;
            });
            _memory.IncrementReferenceCount();
            _memory.Map(Tls, 0, MappedSize, MemoryMapFlags.Private);
        }

        [TearDown]
        public void TearDown()
        {
            _memory.DecrementReferenceCount();
            _ram.Dispose();
        }

        [TestCase((ushort)0, 0x1A8ul)]
        [TestCase((ushort)0xFFFF, 0x1A8ul)]
        [TestCase((ushort)1, 0x1A0ul)]
        public void NameOfAThreadOfTheSdk(ushort version, ulong nameOffset)
        {
            _memory.Write(Tls + 0x1F8, ThreadType);
            _memory.Write(ThreadType + 0x46, version);
            _memory.Write(ThreadType + nameOffset, Name);
            _memory.Write(Name, Encoding.UTF8.GetBytes("MainThread\0"));

            Check("MainThread");
        }

        [Test]
        public void NameOf32BitThread()
        {
            _memory.Write(Tls + 0x1FC, (uint)ThreadType);
            _memory.Write(ThreadType + 0x26, (ushort)1);
            _memory.Write(ThreadType + 0xE4, (uint)Name);
            _memory.Write(Name, Encoding.UTF8.GetBytes("Main32\0"));

            Assert.That(KThread.ReadThreadName(_memory, Tls, true), Is.EqualTo("Main32"));
            Assert.That(_invalidReads, Is.Zero);
        }

        [TestCase(Invalid)]
        [TestCase(0xFFFFFFFFFFFFFFFFul)]
        [TestCase(0xDEADBEEF12345678ul)]
        public void InvalidAddressesAreNotRead(ulong invalid)
        {
            _memory.Write(Tls + 0x1F8, invalid);
            Check("");

            _memory.Write(Tls + 0x1F8, ThreadType);
            _memory.Write(ThreadType + 0x1A8, invalid);
            Check("");
        }

        [Test]
        public void NameStopsWhereTheMemoryEnds()
        {
            _memory.Write(Tls + 0x1F8, ThreadType);
            _memory.Write(ThreadType + 0x1A8, Tls + MappedSize - 2);
            _memory.Write(Tls + MappedSize - 2, Encoding.UTF8.GetBytes("ab"));

            Check("ab");
        }

        [Test]
        public void HomebrewHasNoSdkName()
        {
            _memory.Write(Tls + 0x1E0, 0x21545624u);
            _memory.Write(Tls + 0x1F8, ThreadType);
            _memory.Write(ThreadType + 0x1A8, Name);
            _memory.Write(Name, Encoding.UTF8.GetBytes("garbage\0"));

            Check("");
        }

        private void Check(string expected)
        {
            Assert.That(KThread.ReadThreadName(_memory, Tls, false), Is.EqualTo(expected));
            Assert.That(_invalidReads, Is.Zero, "an invalid address was read");
        }
    }
}
