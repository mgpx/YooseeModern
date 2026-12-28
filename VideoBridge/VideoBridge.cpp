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

struct TimeCallback
{
    std::shared_ptr<msclr::gcroot<Action<Int64>^>> target;
    explicit TimeCallback(Action<Int64>^ action) : target(new msclr::gcroot<Action<Int64>^>(action)) {}
    void operator()(unsigned __int64 value) const
    {
        Action<Int64>^ action = *target;
        if (action != nullptr) action->Invoke(static_cast<Int64>(value));
    }
};

// O SDK exige um destino para a confirmação, que a câmera testada não enviou para a velocidade.
static void ignoreAnswer(unsigned char) {}

// O SDK apaga as listas ao fim do aviso, por isso o conteúdo é copiado aqui.
struct DaysCallback
{
    using Target = Action<int, String^, array<Int64>^>;
    std::shared_ptr<msclr::gcroot<Target^>> target;
    explicit DaysCallback(Target^ action) : target(new msclr::gcroot<Target^>(action)) {}
    void operator()(int error, RecordDateList* list) const
    {
        Target^ action = *target;
        if (action == nullptr || list == nullptr) return;
        auto days = gcnew array<Int64>(static_cast<int>(list->dates.size()));
        for (int i = 0; i < days->Length; ++i)
            days[i] = static_cast<Int64>(list->dates[i]);
        action->Invoke(error, gcnew String(list->deviceId.c_str()), days);
    }
};

struct FilesCallback
{
    using Target = Action<int, String^, array<Int64>^, array<String^>^>;
    std::shared_ptr<msclr::gcroot<Target^>> target;
    explicit FilesCallback(Target^ action) : target(new msclr::gcroot<Target^>(action)) {}
    void operator()(int error, PLaybackMessage* list) const
    {
        Target^ action = *target;
        if (action == nullptr || list == nullptr) return;
        const int count = static_cast<int>(list->nodes.size());
        auto times = gcnew array<Int64>(count * 2);
        auto types = gcnew array<String^>(count);
        for (int i = 0; i < count; ++i)
        {
            times[i * 2] = static_cast<Int64>(list->nodes[i].startTime);
            times[i * 2 + 1] = static_cast<Int64>(list->nodes[i].endTime);
            types[i] = gcnew String(list->nodes[i].recordType.c_str());
        }
        action->Invoke(error, gcnew String(list->deviceId.c_str()), times, types);
    }
};

struct ServiceCallback
{
    using Target = Action<UInt32, int, String^>;
    std::shared_ptr<msclr::gcroot<Target^>> target;
    explicit ServiceCallback(Target^ action) : target(new msclr::gcroot<Target^>(action)) {}
    void operator()(unsigned int request, unsigned short error, void* data, unsigned int size) const
    {
        Target^ action = *target;
        if (action == nullptr) return;
        auto text = data == nullptr || size == 0 ? String::Empty
            : gcnew String(static_cast<char*>(data), 0, static_cast<int>(size), System::Text::Encoding::UTF8);
        action->Invoke(request, error, text);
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

        /// Respostas das consultas de gravações: erro (0 = sucesso), câmera e conteúdo.
        /// Em files, os tempos vêm em pares de início e fim.
        static void ListenRecordings(Action<int, String^, array<Int64>^>^ days,
            Action<int, String^, array<Int64>^, array<String^>^>^ files)
        {
            auto sdk = Sdk();
            sdk->addPlaybackDateListListerner(DaysCallback(days));
            sdk->addPlaybackListListerner(FilesCallback(files));
        }

        /// Tempos em milissegundos desde 1970. Retorna o número do pedido, ou 0 se ele não foi enviado.
        static int RequestRecordingDays(UInt64 deviceId, Int64 from, Int64 to)
        {
            return Sdk()->getPlaybackDateList(std::to_string(deviceId).c_str(), from, to);
        }

        static int RequestRecordings(UInt64 deviceId, Int64 from, Int64 to)
        {
            return Sdk()->getPlaybackList(std::to_string(deviceId).c_str(), from, to);
        }

        /// Respostas do servidor a SendService: número do pedido, erro (0 = sucesso) e texto.
        static void ListenService(Action<UInt32, int, String^>^ answered)
        {
            Sdk()->addSendServiceRespListener(ServiceCallback(answered));
        }

        /// Retorna o número do pedido, ou 0 se ele não foi enviado.
        static UInt32 SendService(String^ topic, String^ message)
        {
            return Sdk()->sendServiceMesg(msclr::interop::marshal_as<std::string>(topic),
                msclr::interop::marshal_as<std::string>(message));
        }

        static void Disconnect()
        {
            auto sdk = IoTVideoSdk::getInstance();
            if (sdk != nullptr)
                sdk->unRegister();
        }

    private:
        static IoTVideoSdk* Sdk()
        {
            auto sdk = IoTVideoSdk::getInstance();
            if (sdk == nullptr)
                throw gcnew InvalidOperationException("O SDK de vídeo não foi inicializado.");
            return sdk;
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

    /// Uma câmera ao vivo ou uma gravação do cartão dela. As chamadas podem demorar e não devem ser feitas na thread da interface.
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

        /// Toca uma gravação do cartão e segue para as próximas. fileStart é o início do arquivo e
        /// position, o instante desejado, em milissegundos; timeChanged recebe microssegundos.
        void StartPlayback(UInt64 deviceId, Int64 fileStart, Int64 position, Action<Int64>^ timeChanged, Action^ fileOver)
        {
            if (deviceId == 0)
                throw gcnew ArgumentException("O identificador da câmera é inválido.", "deviceId");
            auto device = std::to_string(deviceId);
            _frames->Renderer->setPaced(true);
            Player->setTimeListener(TimeCallback(timeChanged));
            Player->setPlaybackFileOverListener(FrameCallback(fileOver));
            Player->mute(true);
            Player->setPlaybackDataResource(&device[0], fileStart, position);
            Player->play();
        }

        void Pause() { Player->pause(); }
        void Resume() { Player->resume(); }

        int Seek(Int64 fileStart, Int64 position)
        {
            return Player->seekPlaybackPosition(fileStart, position, ignoreAnswer);
        }

        /// Deve ser seguido de um Seek imediato; sem ele, a imagem para. Em 4x a câmera manda só quadros-chave
        /// e às vezes congela, sem confirmar o comando. 2x não teve efeito na câmera testada.
        int SetSpeed(float speed) { return Player->setPlaybackSpeed(speed, ignoreAnswer); }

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
