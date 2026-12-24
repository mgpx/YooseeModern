#include <cstdint>
#include <memory>
#include <string>
#include <Windows.h>
#include <msclr/gcroot.h>
#include <msclr/marshal_cppstd.h>
#include <vcclr.h>
#include "IoTVideoPlayer.h"
#include "NativeRenderers.h"

using namespace System;

struct IntCallback
{
    std::shared_ptr<msclr::gcroot<Action<int>^>> target;
    explicit IntCallback(Action<int>^ action) : target(new msclr::gcroot<Action<int>^>(action)) {}
    void operator()(int value) const
    {
        Action<int>^ action = *target;
        if (action != nullptr) action->Invoke(value);
    }
};

struct FrameCallback
{
    std::shared_ptr<msclr::gcroot<Action^>> target;
    explicit FrameCallback(Action^ action) : target(new msclr::gcroot<Action^>(action)) {}
    void operator()() const
    {
        Action^ action = *target;
        if (action != nullptr) action->Invoke();
    }
};

namespace YooseeModern::VideoBridge
{
    /// Conexão única com o servidor de vídeo, compartilhada por todas as câmeras.
    public ref class VideoSession abstract sealed
    {
    public:
        /// Estados informados em linkChanged: 1 = online, 2 = offline, 3 = encerrada por outro login.
        static void Connect(Int64 accessId, String^ accessToken, Action<int>^ linkChanged)
        {
            if (String::IsNullOrWhiteSpace(accessToken))
                throw gcnew ArgumentException("O token de sessão está vazio.", "accessToken");
            auto sdk = IoTVideoSdk::getInstance();
            if (sdk == nullptr)
                throw gcnew InvalidOperationException("O SDK de vídeo não foi inicializado.");

            sdk->addServerLinkStateListener(IntCallback(linkChanged));
            auto token = msclr::interop::marshal_as<std::string>(accessToken);
            auto result = sdk->Register(std::to_string(accessId), token);
            if (result != 0)
                throw gcnew InvalidOperationException(String::Format("O SDK recusou o registro da sessão. Código: {0}.", result));
        }

        static void Disconnect()
        {
            auto sdk = IoTVideoSdk::getInstance();
            if (sdk != nullptr)
                sdk->unRegister();
        }
    };

    /// Imagem mais recente de uma câmera, já no tamanho pedido pela tela.
    public ref class VideoFrameBuffer sealed
    {
    public:
        VideoFrameBuffer(Action^ frameReady) : _renderer(new FrameRenderer(FrameCallback(frameReady))) {}
        ~VideoFrameBuffer() { this->!VideoFrameBuffer(); }
        !VideoFrameBuffer() { delete _renderer; _renderer = nullptr; }

        void SetTargetSize(int width, int height) { Renderer->setTargetSize(width, height); }
        void SetPaused(bool paused) { Renderer->setPaused(paused); }
        Int64 GetFrameSize() { return Renderer->frameSize(); }

        bool CopyTo(IntPtr destination, int stride, int width, int height)
        {
            return Renderer->copyTo(static_cast<uint8_t*>(destination.ToPointer()), stride, width, height);
        }

        /// Entrada usada pelo modo de demonstração, no mesmo caminho das câmeras reais.
        void Push(IntPtr y, IntPtr u, IntPtr v, int width, int height)
        {
            Renderer->push(static_cast<uint8_t*>(y.ToPointer()), static_cast<uint8_t*>(u.ToPointer()),
                static_cast<uint8_t*>(v.ToPointer()), width, height);
        }

    internal:
        property FrameRenderer* Renderer
        {
            FrameRenderer* get()
            {
                if (_renderer == nullptr) throw gcnew ObjectDisposedException("VideoFrameBuffer");
                return _renderer;
            }
        }

    private:
        FrameRenderer* _renderer;
    };

    /// Uma câmera ao vivo. As chamadas podem demorar e não devem ser feitas na thread da interface.
    public ref class VideoPlayer sealed
    {
    public:
        VideoPlayer(VideoFrameBuffer^ frames, Action<int>^ statusChanged, Action<int>^ failed) : _frames(frames)
        {
            _audio = new WaveAudioRender();
            _player = new IoTVideoPlayer();
            _player->setStatusListener(IntCallback(statusChanged));
            _player->setErrorListener(IntCallback(failed));
            _player->setVideoRender(frames->Renderer);
            _player->setAudioRender(_audio);
        }

        void Start(UInt64 deviceId, int definition)
        {
            if (deviceId == 0)
                throw gcnew ArgumentException("O identificador da câmera é inválido.", "deviceId");
            auto device = std::to_string(deviceId);
            Player->mute(true);
            Player->setDataResource(&device[0], CONNECT_LIVE, static_cast<DEFINITION>(definition), 0);
            Player->play();
        }

        /// 0 = econômica, 1 = SD, 2 = HD. Retorna negativo se o SDK recusar.
        int SetDefinition(int definition) { return Player->changeDefinition(static_cast<DEFINITION>(definition)); }

        void SetMuted(bool muted)
        {
            Player->mute(muted);
            if (muted) _audio->release();
        }

        void Move(int direction)
        {
            if (direction < 0 || direction > 3)
                throw gcnew ArgumentOutOfRangeException("direction");
            auto json = std::string("{\"type\":2,\"data\":{\"dir\":") + std::to_string(direction) + "}}";
            if (Player->sendUserData(reinterpret_cast<uint8_t*>(&json[0]), static_cast<int>(json.size())) < 0)
                throw gcnew InvalidOperationException("O SDK recusou o comando de movimento.");
        }

        ~VideoPlayer()
        {
            if (_player == nullptr)
                return;
            _player->stop();
            _player->release();
            delete _player;
            _player = nullptr;
            delete _audio;
            _audio = nullptr;
            _frames = nullptr;
        }

    private:
        property IoTVideoPlayer* Player
        {
            IoTVideoPlayer* get()
            {
                if (_player == nullptr) throw gcnew ObjectDisposedException("VideoPlayer");
                return _player;
            }
        }

        IoTVideoPlayer* _player;
        WaveAudioRender* _audio;
        VideoFrameBuffer^ _frames;
    };
}
