#pragma once
#include <cstdint>
#include <functional>
#include <memory>
#include "IoTVideoPlayer.h"

/// Recebe quadros YUV do SDK e guarda só o mais recente, em BGRA e já no tamanho do quadro na tela.
/// Compilado como código nativo: roda nas threads de vídeo do SDK, para cada imagem recebida.
class FrameRenderer final : public VideoRender
{
public:
    explicit FrameRenderer(std::function<void()> frameReady);
    ~FrameRenderer() override;

    void init(AVHeader*) override {}
    void frameUpdate(AVData* data) override;
    void release() override {}

    void push(const uint8_t* y, const uint8_t* u, const uint8_t* v, int width, int height);
    void setTargetSize(int width, int height);
    void setPaused(bool paused);
    /// Gravações: o SDK supõe uma taxa fixa e adianta o vídeo; aqui cada quadro espera o seu horário.
    void setPaced(bool paced);
    /// Largura nos 32 bits altos e altura nos baixos; zero se ainda não há imagem.
    int64_t frameSize() const;
    bool copyTo(uint8_t* destination, int stride, int width, int height);

private:
    struct State;
    std::unique_ptr<State> _state;
};

/// Reproduz o som recebido. O dispositivo de áudio só é aberto quando chega som de fato.
class WaveAudioRender final : public AudioRender
{
public:
    WaveAudioRender();
    ~WaveAudioRender() override;
    void init(AVHeader* header) override;
    void frameUpdate(AVData* data) override;
    void release() override;

private:
    struct State;
    std::unique_ptr<State> _state;
};
