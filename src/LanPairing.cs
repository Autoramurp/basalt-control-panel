using System;

namespace BasaltLauncher
{
    /// <summary>
    /// A pending or recently resolved LAN pairing request from a first-party client such as kaelo.
    /// The API key is never stored in the request; approved polls read it from the live companion state.
    /// </summary>
    internal sealed class LanPairRequest
    {
        internal string RequestId;
        internal string RemoteIp;
        internal string App;
        internal string ClientId;
        internal string DisplayName;
        internal string DeviceModel;
        internal string Os;
        internal string AppVersion;
        internal string VerifyCode;
        internal string Status;
        internal bool Prompted;
        internal DateTime CreatedUtc;
        internal DateTime ExpiresUtc;
        internal DateTime ApprovedUtc;

        internal LanPairRequest Clone()
        {
            return new LanPairRequest
            {
                RequestId = RequestId,
                RemoteIp = RemoteIp,
                App = App,
                ClientId = ClientId,
                DisplayName = DisplayName,
                DeviceModel = DeviceModel,
                Os = Os,
                AppVersion = AppVersion,
                VerifyCode = VerifyCode,
                Status = Status,
                Prompted = Prompted,
                CreatedUtc = CreatedUtc,
                ExpiresUtc = ExpiresUtc,
                ApprovedUtc = ApprovedUtc
            };
        }
    }
}