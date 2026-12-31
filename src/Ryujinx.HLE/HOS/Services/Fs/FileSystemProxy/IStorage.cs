using LibHac;
using LibHac.Common;
using LibHac.Fs;
using LibHac.Sf;
using Ryujinx.Common;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using Ryujinx.Memory;
using System.Threading;

namespace Ryujinx.HLE.HOS.Services.Fs.FileSystemProxy
{
    class IStorage : DisposableIpcService
    {
        private SharedRef<LibHac.FsSrv.Sf.IStorage> _baseStorage;

        public IStorage(ref SharedRef<LibHac.FsSrv.Sf.IStorage> baseStorage)
        {
            _baseStorage = SharedRef<LibHac.FsSrv.Sf.IStorage>.CreateMove(ref baseStorage);
        }

        private const string Xc2JpTitleId = "0100f3400332c000";
        private const string Xc2GlobalTitleId = "0100e95004038000";
        private static bool IsXc2 => TitleIDs.CurrentApplication.Value.OrDefault() is Xc2GlobalTitleId or Xc2JpTitleId;

        [CommandCmif(0)]
        // Read(u64 offset, u64 length) -> buffer<u8, 0x46, 0> buffer
        public ResultCode Read(ServiceCtx context)
        {
            ulong offset = context.RequestData.ReadUInt64();
            ulong size = context.RequestData.ReadUInt64();

            if (context.Request.ReceiveBuff.Count > 0)
            {
                ulong bufferAddress = context.Request.ReceiveBuff[0].Position;
                ulong bufferLen = context.Request.ReceiveBuff[0].Size;

                // Use smaller length to avoid overflows.
                if (size > bufferLen)
                {
                    size = bufferLen;
                }

                using WritableRegion region = context.Memory.GetWritableRegion(bufferAddress, (int)bufferLen, true);
                Result result;

                try
                {
                    result = _baseStorage.Get.Read((long)offset, new OutBuffer(region.Memory.Span), (long)size);
                }
                catch (HorizonResultException hre) when (hre.IsOfResultType(ResultFs.NonRealDataVerificationFailed))
                {
                    Logger.Error?.Print(LogClass.ServiceFs, 
                        $"Encountered corrupted data in filesystem storage @ offset 0x{offset:X8}, size 0x{size:X8}. " +
                        "Please redump the current game and/or update from your console.");
                    result = ResultFs.NonRealDataVerificationFailed;
                }

                if (context.Device.DirtyHacks.IsEnabled(DirtyHack.Xc2MenuSoftlockFix) && IsXc2)
                {
                    // Add a load-bearing sleep to avoid XC2 softlock
                    // https://web.archive.org/web/20240728045136/https://github.com/Ryujinx/Ryujinx/issues/2357
                    Thread.Sleep(2);
                }

                return (ResultCode)result.Value;
            }

            return ResultCode.Success;
        }

        [CommandCmif(4)]
        // GetSize() -> u64 size
        public ResultCode GetSize(ServiceCtx context)
        {
            Result result = _baseStorage.Get.GetSize(out long size);

            context.ResponseData.Write(size);

            return (ResultCode)result.Value;
        }

        [CommandCmif(10)] // 23.0.0+ (IStorageForBatchRead::BatchRead)
        // BatchRead(buffer<s64, 5> offsets) -> (buffer<u8, 0x46> buf0, ..., buffer<u8, 0x46> buf6)
        public ResultCode BatchRead(ServiceCtx context)
        {
            ulong offsetsPos = 0;
            ulong offsetsSize = 0;

            if (context.Request.SendBuff.Count > 0 && context.Request.SendBuff[0].Size >= sizeof(long))
            {
                offsetsPos = context.Request.SendBuff[0].Position;
                offsetsSize = context.Request.SendBuff[0].Size;
            }
            else if (context.Request.PtrBuff.Count > 0 && context.Request.PtrBuff[0].Size >= sizeof(long))
            {
                offsetsPos = context.Request.PtrBuff[0].Position;
                offsetsSize = context.Request.PtrBuff[0].Size;
            }

            int offsetCount = (int)(offsetsSize / sizeof(long));
            int count = System.Math.Min(offsetCount, context.Request.ReceiveBuff.Count);

            for (int i = 0; i < count; i++)
            {
                long offset = context.Memory.Read<long>(offsetsPos + (ulong)(i * sizeof(long)));
                ulong bufferAddress = context.Request.ReceiveBuff[i].Position;
                ulong bufferLen = context.Request.ReceiveBuff[i].Size;

                if (bufferAddress == 0 || bufferLen == 0)
                {
                    continue;
                }

                using WritableRegion region = context.Memory.GetWritableRegion(bufferAddress, (int)bufferLen, true);
                Result result;

                try
                {
                    result = _baseStorage.Get.Read(offset, new OutBuffer(region.Memory.Span), (long)bufferLen);
                }
                catch (HorizonResultException hre) when (hre.IsOfResultType(ResultFs.NonRealDataVerificationFailed))
                {
                    Logger.Error?.Print(LogClass.ServiceFs,
                        $"Encountered corrupted data in filesystem storage (BatchRead[{i}]) @ offset 0x{offset:X8}, size 0x{bufferLen:X8}.");
                    result = ResultFs.NonRealDataVerificationFailed;
                }

                if (result.IsFailure())
                {
                    return (ResultCode)result.Value;
                }
            }

            return ResultCode.Success;
        }

        protected override void Dispose(bool isDisposing)
        {
            if (isDisposing)
            {
                _baseStorage.Destroy();
            }
        }
    }
}
