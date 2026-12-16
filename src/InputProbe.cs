using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Linq;

namespace SoundStream
{
    // Same WASAPI capture path as live transmission. The only programme
    // samples sent are zeros. The engine discards the captured voice.
    internal static class InputProbe
    {
        public const int Ok=0, Invalid=2, NotFound=3, Missing=4, NoResponse=5, Failed=6, Access=7, Busy=8;
        public static int Check(Guid id)
        {
            try {
                var d=Devices.ScanAudio().Mics.FirstOrDefault(x=>x.Id.EndsWith(id.ToString("B"),StringComparison.OrdinalIgnoreCase));
                if(d==null) return NotFound;
                DirectSetup setup=DirectSetup.From(d);
                if(setup==null || !setup.Configured()) return Missing;
                int error=0;
                using(var bus=new DirectBus(setup.AudioPath))
                using(var engine=new Engine(e=>Interlocked.Exchange(ref error,1))) {
                    engine.DirectOutput=bus.Send;
                    engine.Start(-1,null,d.Id);
                    var time=Stopwatch.StartNew();
                    int pulses=0;
                    uint last=0;
                    while(time.ElapsedMilliseconds<3100 && Volatile.Read(ref error)==0) {
                        Thread.Sleep(45);
                        uint tick=bus.Heartbeat;
                        if(tick!=0 && tick!=last && bus.Connected) {
                            last=tick;
                            if(++pulses>=4) return Ok;
                        }
                    }
                    if(Volatile.Read(ref error)!=0) return Failed;
                }
                return setup.Configured()?NoResponse:Missing;
            } catch(UnauthorizedAccessException) { return Access; }
            catch(Exception e) {
                if(e.GetBaseException().HResult==unchecked((int)0x80070005)) return Access;
                return Failed;
            }
        }
        public static string Message(int result)
        {
            switch(result) {
                case Ok: return Ui.T("Эффект отвечает на этом микрофоне. Можно начинать передачу.", "The effect is working on this microphone. You can start streaming.");
                case NotFound: return Ui.T("Микрофон отключён. Подключи его и повтори проверку.", "The microphone is disconnected. Connect it and run the check again.");
                case Missing: return Ui.T(
                    "Windows сбросила подключение эффекта. Нажми «Восстановить». Другие эффекты не изменены.",
                    "Windows disconnected the effect. Click Repair. Other effects are unchanged.");
                case Access: return Ui.T(
                    "Нет доступа к микрофону или к буферу. Проверь разрешения Windows для классических приложений.",
                    "Cannot access the microphone or the audio buffer. Check microphone permissions for desktop apps in Windows.");
                case NoResponse: return Ui.T(
                    "Эффект привязан, но Windows не вернула сигнал. Закрой приложения с микрофоном и повтори проверку. Возможны ограничения драйвера или подписи.",
                    "The effect is connected, but Windows returned no signal. Close other apps using the microphone and try again. Driver or signing restrictions may apply.");
                case Busy: return Ui.T("Сначала останови текущую передачу.", "Stop the current stream first.");
                default: return Ui.T(
                    "Не удалось открыть выбранный микрофон. Проверь, доступен ли он другим программам.",
                    "Could not open the selected microphone. Check whether other apps can use it.");
            }
        }
    }
}
