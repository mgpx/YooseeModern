#include <cstdint>
#include <memory>
#include <string>
#include <vector>
#include <mutex>
#include <Windows.h>
#include <mmsystem.h>
#include <msclr/gcroot.h>
#include <msclr/marshal_cppstd.h>
#include <vcclr.h>
#include "IoTVideoPlayer.h"
#include "videorendercase.h"

using namespace System;

class WaveAudioRender final : public AudioRender
{
public:
    ~WaveAudioRender() override { release(); }

    void init(AVHeader* header) override
    {
        std::lock_guard<std::mutex> guard(_mutex);
        closeDevice();
        _done = CreateEvent(nullptr, FALSE, FALSE, nullptr);
        if (header == nullptr || header->audioSampleRate <= 0 || header->audioBitWidth != 16)
            return;

        WAVEFORMATEX format{};
        format.wFormatTag = WAVE_FORMAT_PCM;
        format.nChannels = static_cast<WORD>(header->audioMode > 0 ? header->audioMode : 1);
        format.nSamplesPerSec = static_cast<DWORD>(header->audioSampleRate);
        format.wBitsPerSample = 16;
        format.nBlockAlign = format.nChannels * format.wBitsPerSample / 8;
        format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
        if (waveOutOpen(&_output, WAVE_MAPPER, &format, reinterpret_cast<DWORD_PTR>(_done), 0, CALLBACK_EVENT) != MMSYSERR_NOERROR)
            _output = nullptr;
    }

    void frameUpdate(AVData* data) override
    {
        if (data == nullptr || data->data == nullptr || data->size == 0)
            return;
        std::lock_guard<std::mutex> guard(_mutex);
        if (_output == nullptr || _done == nullptr)
            return;

        std::vector<char> copy(data->data, data->data + data->size);
        WAVEHDR buffer{};
        buffer.lpData = copy.data();
        buffer.dwBufferLength = static_cast<DWORD>(copy.size());
        if (waveOutPrepareHeader(_output, &buffer, sizeof(buffer)) != MMSYSERR_NOERROR)
            return;
        ResetEvent(_done);
        if (waveOutWrite(_output, &buffer, sizeof(buffer)) == MMSYSERR_NOERROR)
            WaitForSingleObject(_done, 5000);
        waveOutUnprepareHeader(_output, &buffer, sizeof(buffer));
    }

    void release() override
    {
        std::lock_guard<std::mutex> guard(_mutex);
        closeDevice();
    }

private:
    void closeDevice()
    {
        if (_output != nullptr)
        {
            waveOutReset(_output);
            waveOutClose(_output);
            _output = nullptr;
        }
        if (_done != nullptr)
        {
            CloseHandle(_done);
            _done = nullptr;
        }
    }

    HWAVEOUT _output = nullptr;
    HANDLE _done = nullptr;
    std::mutex _mutex;
};

struct PlayerCallbacks
{
    msclr::gcroot<Action<int>^> status;
    msclr::gcroot<Action<int>^> error;
};

struct PlayerStatusListener
{
    std::shared_ptr<PlayerCallbacks> callbacks;
    void operator()(int status) const
    {
        Action<int>^ callback = callbacks->status;
        if (callback != nullptr) callback->Invoke(status);
    }
};

struct PlayerErrorListener
{
    std::shared_ptr<PlayerCallbacks> callbacks;
    void operator()(int error) const
    {
        Action<int>^ callback = callbacks->error;
        if (callback != nullptr) callback->Invoke(error);
    }
};

namespace YooseeModern::VideoBridge
{
    public ref class VideoSdkBridge sealed
    {
    public:
        VideoSdkBridge() : _sdk(IntPtr::Zero), _player(IntPtr::Zero), _renderer(IntPtr::Zero),
            _audioRenderer(IntPtr::Zero), _statusCallback(nullptr), _errorCallback(nullptr), _registered(false) {}

        void SetCallbacks(Action<int>^ statusCallback, Action<int>^ errorCallback)
        {
            _statusCallback = statusCallback;
            _errorCallback = errorCallback;
        }

        void Register(Int64 accessId, String^ accessToken)
        {
            if (String::IsNullOrWhiteSpace(accessToken))
                throw gcnew ArgumentException("O token de sessão está vazio.", "accessToken");

            auto sdk = IoTVideoSdk::getInstance();
            if (sdk == nullptr)
                throw gcnew InvalidOperationException("O SDK de vídeo não foi inicializado.");

            auto token = msclr::interop::marshal_as<std::string>(accessToken);
            sdk->Register(accessId, token);
            _sdk = IntPtr(sdk);
            _registered = true;
        }

        void StartLive(UInt64 deviceId, IntPtr windowHandle)
        {
            if (!_registered || _sdk == IntPtr::Zero)
                throw gcnew InvalidOperationException("Registre a sessão antes de abrir uma câmera.");
            if (deviceId == 0 || windowHandle == IntPtr::Zero)
                throw gcnew ArgumentException("O identificador ou a janela da câmera é inválido.");

            Stop();
            auto player = new IoTVideoPlayer();
            auto renderer = new VideoRenderCase(static_cast<HWND>(windowHandle.ToPointer()));
            auto audioRenderer = new WaveAudioRender();
            _player = IntPtr(player);
            _renderer = IntPtr(renderer);
            _audioRenderer = IntPtr(audioRenderer);

            auto callbacks = std::shared_ptr<PlayerCallbacks>(new PlayerCallbacks());
            callbacks->status = _statusCallback;
            callbacks->error = _errorCallback;
            player->setStatusListener(PlayerStatusListener{ callbacks });
            player->setErrorListener(PlayerErrorListener{ callbacks });
            player->setVideoRender(renderer);
            player->setAudioRender(audioRenderer);
            player->setDataResource(deviceId, 1, VIDEO_DEFINITION_HD);
            player->play();
        }

        void SetMuted(bool muted)
        {
            if (_player == IntPtr::Zero)
                throw gcnew InvalidOperationException("Inicie uma câmera antes de alterar o áudio.");
            reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->mute(muted);
        }

        void SendPtz(int direction)
        {
            if (_player == IntPtr::Zero)
                throw gcnew InvalidOperationException("Inicie uma câmera antes de mover a câmera.");
            if (direction < 0 || direction > 3)
                throw gcnew ArgumentOutOfRangeException("direction");

            auto json = std::string("{\"type\":2,\"data\":{\"dir\":") + std::to_string(direction) + "}}";
            auto result = reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->setUserData(
                reinterpret_cast<uint8_t*>(json.data()), static_cast<int>(json.size()));
            if (result < 0)
                throw gcnew InvalidOperationException("O SDK recusou o comando de movimento PTZ.");
        }

        void StartTalk()
        {
            if (_player == IntPtr::Zero)
                throw gcnew InvalidOperationException("Inicie uma câmera antes de falar pelo intercom.");
            reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->startTalk();
        }

        void StopTalk()
        {
            if (_player != IntPtr::Zero)
                reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->stopTalk();
        }

        void Stop()
        {
            if (_player != IntPtr::Zero)
            {
                reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->stopTalk();
                reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer())->stop();
            }
        }

        void Unregister()
        {
            Stop();
            if (_player != IntPtr::Zero)
            {
                auto player = reinterpret_cast<IoTVideoPlayer*>(_player.ToPointer());
                player->release();
                delete player;
                _player = IntPtr::Zero;
                delete reinterpret_cast<VideoRenderCase*>(_renderer.ToPointer());
                delete reinterpret_cast<WaveAudioRender*>(_audioRenderer.ToPointer());
                _renderer = IntPtr::Zero;
                _audioRenderer = IntPtr::Zero;
            }
            if (_registered && _sdk != IntPtr::Zero)
            {
                reinterpret_cast<IoTVideoSdk*>(_sdk.ToPointer())->unRegister();
                _registered = false;
                _sdk = IntPtr::Zero;
            }
        }

        ~VideoSdkBridge()
        {
            Unregister();
            GC::SuppressFinalize(this);
        }

    private:
        IntPtr _sdk;
        IntPtr _player;
        IntPtr _renderer;
        IntPtr _audioRenderer;
        Action<int>^ _statusCallback;
        Action<int>^ _errorCallback;
        bool _registered;
    };
}
