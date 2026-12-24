#include <windows.h>
#include <dwmapi.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <wrl.h>
#include <mmsystem.h>
#include <cstdio>
#include <cmath>
#include <thread>
#include <vector>
using namespace Microsoft::WRL;
class ActivationHandler
            : public RuntimeClass<RuntimeClassFlags<ClassicCom>, FtmBase, IActivateAudioInterfaceCompletionHandler>
        {
        public:
            ActivationHandler() : done(CreateEventW(nullptr, TRUE, FALSE, nullptr)) {}
            ~ActivationHandler() override { CloseHandle(done); }

            STDMETHOD(ActivateCompleted)(IActivateAudioInterfaceAsyncOperation* operation) override
            {
                HRESULT activateResult = E_FAIL;
                ComPtr<IUnknown> unknown;
                HRESULT hr = operation->GetActivateResult(&activateResult, &unknown);
                result = FAILED(hr) ? hr : activateResult;
                if (SUCCEEDED(result)) result = unknown.As(&client);
                SetEvent(done);
                return S_OK;
            }

            HANDLE done;
            HRESULT result = E_FAIL;
            ComPtr<IAudioClient> client;
        };

        HRESULT ActivateProcessLoopback(DWORD pid, bool include, ComPtr<IAudioClient>& client)
        {
            AUDIOCLIENT_ACTIVATION_PARAMS params{};
            params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
            params.ProcessLoopbackParams.TargetProcessId = pid;
            params.ProcessLoopbackParams.ProcessLoopbackMode = include
                ? PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
                : PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE;
            PROPVARIANT pv{};
            pv.vt = VT_BLOB;
            pv.blob.cbSize = sizeof(params);
            pv.blob.pBlobData = reinterpret_cast<BYTE*>(&params);

            auto handler = Make<ActivationHandler>();
            ComPtr<IActivateAudioInterfaceAsyncOperation> operation;
            HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient), &pv,
                handler.Get(), &operation);
            if (FAILED(hr)) return hr;
            if (WaitForSingleObject(handler->done, 5000) != WAIT_OBJECT_0) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            if (FAILED(handler->result)) return handler->result;
            client = handler->client;
            return S_OK;
        }

        long long clockUs(){LARGE_INTEGER t,f;QueryPerformanceCounter(&t);QueryPerformanceFrequency(&f);return (long long)(1e6*t.QuadPart/f.QuadPart);}
#define CHECK(x) if(FAILED(x)){printf("fail %d\n",__LINE__);exit(1);}
void capture(const char* name, int delay){ Sleep(delay);
 CoInitializeEx(nullptr, COINIT_MULTITHREADED);ComPtr<IAudioClient> ac;
 CHECK(ActivateProcessLoopback(GetCurrentProcessId(),true,ac))
 WAVEFORMATEX fmt={WAVE_FORMAT_IEEE_FLOAT,2,48000,384000,8,32,0};
 CHECK(ac->Initialize(AUDCLNT_SHAREMODE_SHARED,AUDCLNT_STREAMFLAGS_LOOPBACK|AUDCLNT_STREAMFLAGS_EVENTCALLBACK,1000000,0,&fmt,nullptr))
 HANDLE ready=CreateEventW(nullptr,FALSE,FALSE,nullptr);CHECK(ac->SetEventHandle(ready))
 ComPtr<IAudioCaptureClient> cap;CHECK(ac->GetService(IID_PPV_ARGS(&cap))) CHECK(ac->Start())
 long long last=0,stop=clockUs()+11500000-delay;
 while(clockUs()<stop){
  WaitForSingleObject(ready,100);UINT32 n=0;
  while(SUCCEEDED(cap->GetNextPacketSize(&n)) && n){
   BYTE* b; DWORD flags; UINT64 pos,stamp;CHECK(cap->GetBuffer(&b,&n,&flags,&pos,&stamp))
   if(!(flags&AUDCLNT_BUFFERFLAGS_SILENT))for(unsigned i=0;i<n;i++)if(fabs(((float*)b)[i*2])>0.002){
    long long qpc=stamp/10+i*1000000LL/48000;
    if(qpc-last>300000){printf("%s %lld %lld %lu\n",name,qpc,clockUs(),flags);fflush(stdout);}last=qpc;break;
   }
   cap->ReleaseBuffer(n);
  }
 }
 ac->Stop();CloseHandle(ready);
}
int main(){
 std::thread listener(capture,"tone",0);std::thread late(capture,"late",2250);
 HWND win=CreateWindowExW(0,L"STATIC",L"Muninn synthetic AV timing",WS_POPUP|WS_VISIBLE|SS_BLACKRECT,100,120,640,360,0,0,GetModuleHandle(nullptr),0);
 if(!win)return 1;printf("hwnd %lld\n",(long long)win);fflush(stdout);
 WAVEFORMATEX fmt={WAVE_FORMAT_PCM,2,48000,192000,4,16,0};HWAVEOUT wave;
 if(waveOutOpen(&wave,WAVE_MAPPER,&fmt,0,0,CALLBACK_NULL))return 2;
 std::vector<short> data(12*48000*2);for(int i=0;i<12*48000;i++)if(i%48000<6000)data[2*i]=data[2*i+1]=(short)(490*sin(i*3.14159265359/24));
 WAVEHDR hdr{};hdr.lpData=(LPSTR)data.data();hdr.dwBufferLength=(DWORD)data.size()*2;
 waveOutPrepareHeader(wave,&hdr,sizeof(hdr));Sleep(500);
 timeBeginPeriod(1); auto start=clockUs();waveOutWrite(wave,&hdr,sizeof(hdr));int prev=-1, tick=-1;
 for(;clockUs()-start<10500000;){
  MSG msg;while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){TranslateMessage(&msg);DispatchMessageW(&msg);}
  auto elapsed=clockUs()-start;int on=elapsed%1000000<125000;
  if(elapsed/16000!=tick){
   tick=(int)(elapsed/16000);HDC dc=GetDC(win);auto before=clockUs();PatBlt(dc,0,0,640,360,on?WHITENESS:BLACKNESS);
   PatBlt(dc,0,0,tick%99,12,on?BLACKNESS:WHITENESS);GdiFlush();ReleaseDC(win,dc);
   if(on && prev!=on){auto after=clockUs();DwmFlush();printf("flash %lld %lld %lld\n",before,after,clockUs());fflush(stdout);}prev=on;
  }
  Sleep(1);
 }
 waveOutReset(wave);waveOutUnprepareHeader(wave,&hdr,sizeof(hdr));waveOutClose(wave);timeEndPeriod(1);DestroyWindow(win);listener.join();late.join();
}
