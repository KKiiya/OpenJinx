using NUnit.Framework;
using Ryujinx.HLE.HOS.Applets.MiiEdit;
using System;
using System.Buffers.Binary;

namespace Ryujinx.Tests.HLE
{
    public class MiiEditAppletTests
    {
        [Test]
        public void BuildCancelResponse_V3AppendMii_ReturnsValid0x20CancelOutput()
        {
            byte[] input = new byte[0x100];
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(0, 4), 3);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4, 4), MiiEditApplet.ModeAppendMii);

            (int version, int mode) = MiiEditApplet.ParseInputHeader(input);
            Assert.That(version, Is.EqualTo(3));
            Assert.That(mode, Is.EqualTo(MiiEditApplet.ModeAppendMii));

            byte[] output = MiiEditApplet.BuildCancelResponse(version, mode);
            Assert.That(output.Length, Is.EqualTo(MiiEditApplet.AppletOutputSize));
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(0, 4)), Is.EqualTo(MiiEditApplet.ResultCancel));
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(4, 4)), Is.EqualTo(-1));
        }

        [Test]
        public void BuildCancelResponse_V4CreateMii_ReturnsValid0x80CancelOutput()
        {
            byte[] input = new byte[0x100];
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(0, 4), 4);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4, 4), MiiEditApplet.ModeCreateMii);

            (int version, int mode) = MiiEditApplet.ParseInputHeader(input);
            byte[] output = MiiEditApplet.BuildCancelResponse(version, mode);

            Assert.That(output.Length, Is.EqualTo(MiiEditApplet.AppletOutputForCharInfoEditingSize));
            Assert.That(BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(0, 4)), Is.EqualTo(MiiEditApplet.ResultCancel));
        }
    }
}
