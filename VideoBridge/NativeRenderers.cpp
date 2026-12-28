#include "NativeRenderers.h"
#include <Windows.h>
#include <mmsystem.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <mutex>
#include <thread>
#include <vector>

struct FrameRenderer::State
{
    std::function<void()> frameReady;
    mutable std::mutex mutex;
    std::vector<uint8_t> pixels;
    std::vector<uint32_t> columns;
    std::vector<int> starts;
    int sourceWidth = 0, sourceHeight = 0;
    int width = 0, height = 0;
    int targetWidth = 640, targetHeight = 360;
    std::atomic<bool> paused{ false };
    std::atomic<bool> paced{ false };
    // Só usados na thread de vídeo do SDK.
    std::chrono::steady_clock::time_point paceStart;
    int64_t firstPts = 0, lastPts = 0;

    /// pts em microssegundos. A espera é curta para não prender o SDK ao fechar.
    void pace(int64_t pts)
    {
        using namespace std::chrono;
        const auto now = steady_clock::now();
        const auto due = paceStart + microseconds(pts - firstPts);
        const bool jumped = pts <= lastPts || pts - lastPts > 1000000;
        lastPts = pts;
        // Primeiro quadro, salto, avanço rápido ou atraso: a contagem recomeça daqui.
        if (jumped || now > due + milliseconds(300))
        {
            paceStart = now;
            firstPts = pts;
            return;
        }
        if (due > now)
            std::this_thread::sleep_for((std::min)(duration_cast<microseconds>(due - now), microseconds(200000)));
    }

    void fit(int w, int h)
    {
        // Mantém a proporção e nunca amplia: a ampliação fica com a placa de vídeo.
        const double scale = (std::min)({ 1.0, static_cast<double>(targetWidth) / w, static_cast<double>(targetHeight) / h });
        const int fittedWidth = (std::max)(2, static_cast<int>(w * scale + 0.5));
        const int fittedHeight = (std::max)(2, static_cast<int>(h * scale + 0.5));
        if (fittedWidth == width && fittedHeight == height && sourceWidth == w && sourceHeight == h)
            return;
        sourceWidth = w;
        sourceHeight = h;
        width = fittedWidth;
        height = fittedHeight;
        std::vector<uint8_t>(static_cast<size_t>(width) * height * 4).swap(pixels);
        columns.assign(w, 0);
        starts.resize(width + 1);
        for (int x = 0; x <= width; ++x)
            starts[x] = static_cast<int>(static_cast<int64_t>(x) * w / width);
    }
};

static inline uint8_t clampByte(int value)
{
    return static_cast<uint8_t>(value < 0 ? 0 : value > 255 ? 255 : value);
}

FrameRenderer::FrameRenderer(std::function<void()> frameReady) : _state(new State())
{
    _state->frameReady = std::move(frameReady);
}

FrameRenderer::~FrameRenderer() = default;

void FrameRenderer::frameUpdate(AVData* data)
{
    if (data == nullptr)
        return;
    if (_state->paced)
        _state->pace(static_cast<int64_t>(data->pts));
    push(data->data, data->data1, data->data2, static_cast<int>(data->width), static_cast<int>(data->height));
}

void FrameRenderer::push(const uint8_t* y, const uint8_t* u, const uint8_t* v, int width, int height)
{
    auto& s = *_state;
    if (s.paused || y == nullptr || u == nullptr || v == nullptr || width < 2 || height < 2 || width > 8192 || height > 8192)
        return;
    {
        std::lock_guard<std::mutex> guard(s.mutex);
        s.fit(width, height);
        const int chromaStride = width / 2;
        for (int row = 0; row < s.height; ++row)
        {
            const int top = static_cast<int>(static_cast<int64_t>(row) * height / s.height);
            const int bottom = (std::max)(top + 1, static_cast<int>(static_cast<int64_t>(row + 1) * height / s.height));
            // Média da área de origem, para não serrilhar ao reduzir.
            uint32_t* sums = s.columns.data();
            const uint8_t* first = y + static_cast<size_t>(top) * width;
            for (int x = 0; x < width; ++x)
                sums[x] = first[x];
            for (int line = top + 1; line < bottom; ++line)
            {
                const uint8_t* source = y + static_cast<size_t>(line) * width;
                for (int x = 0; x < width; ++x)
                    sums[x] += source[x];
            }

            const int narrow = width / s.width;
            const uint32_t inverse[2] = { 65536u / (narrow * (bottom - top)), 65536u / ((narrow + 1) * (bottom - top)) };
            const int chromaRow = (std::min)((top + bottom) / 4, height / 2 - 1);
            const uint8_t* lineU = u + static_cast<size_t>(chromaRow) * chromaStride;
            const uint8_t* lineV = v + static_cast<size_t>(chromaRow) * chromaStride;
            uint8_t* out = s.pixels.data() + static_cast<size_t>(row) * s.width * 4;
            for (int x = 0; x < s.width; ++x, out += 4)
            {
                const int left = s.starts[x], right = s.starts[x + 1];
                uint32_t sum = 0;
                for (int i = left; i < right; ++i)
                    sum += sums[i];
                const int luma = static_cast<int>((sum * inverse[right - left - narrow] + 32768u) >> 16);
                const int chromaColumn = (std::min)((left + right) / 4, chromaStride - 1);
                const int c = 298 * (luma - 16) + 128;
                const int d = lineU[chromaColumn] - 128;
                const int e = lineV[chromaColumn] - 128;
                out[0] = clampByte((c + 516 * d) >> 8);
                out[1] = clampByte((c - 100 * d - 208 * e) >> 8);
                out[2] = clampByte((c + 409 * e) >> 8);
                out[3] = 255;
            }
        }
    }
    if (s.frameReady)
        s.frameReady();
}

void FrameRenderer::setTargetSize(int width, int height)
{
    std::lock_guard<std::mutex> guard(_state->mutex);
    _state->targetWidth = (std::max)(2, width);
    _state->targetHeight = (std::max)(2, height);
}

void FrameRenderer::setPaused(bool paused) { _state->paused = paused; }
void FrameRenderer::setPaced(bool paced) { _state->paced = paced; }

int64_t FrameRenderer::frameSize() const
{
    std::lock_guard<std::mutex> guard(_state->mutex);
    return (static_cast<int64_t>(_state->width) << 32) | static_cast<uint32_t>(_state->height);
}

bool FrameRenderer::copyTo(uint8_t* destination, int stride, int width, int height)
{
    std::lock_guard<std::mutex> guard(_state->mutex);
    const auto& s = *_state;
    if (destination == nullptr || width != s.width || height != s.height || stride < width * 4)
        return false;
    for (int row = 0; row < height; ++row)
        memcpy(destination + static_cast<size_t>(row) * stride, s.pixels.data() + static_cast<size_t>(row) * width * 4,
            static_cast<size_t>(width) * 4);
    return true;
}

struct WaveAudioRender::State
{
    struct Block
    {
        WAVEHDR header{};
        std::vector<uint8_t> samples;
    };
    std::mutex mutex;
    HWAVEOUT output = nullptr;
    WAVEFORMATEX format{};
    std::array<Block, 12> blocks;

    void close()
    {
        if (output == nullptr)
            return;
        waveOutReset(output);
        for (auto& block : blocks)
        {
            if ((block.header.dwFlags & WHDR_PREPARED) != 0)
                waveOutUnprepareHeader(output, &block.header, sizeof(block.header));
            block.header = WAVEHDR{};
        }
        waveOutClose(output);
        output = nullptr;
    }
};

WaveAudioRender::WaveAudioRender() : _state(new State()) {}
WaveAudioRender::~WaveAudioRender() { release(); }

void WaveAudioRender::init(AVHeader* header)
{
    std::lock_guard<std::mutex> guard(_state->mutex);
    _state->close();
    auto& format = _state->format;
    format = WAVEFORMATEX{};
    // O SDK informa códigos: largura 1 = 16 bits; modo 0 = mono, 1 = estéreo.
    if (header == nullptr || header->audioSampleRate <= 0 || (header->audioBitWidth != 1 && header->audioBitWidth != 16))
        return;
    format.wFormatTag = WAVE_FORMAT_PCM;
    format.nChannels = header->audioMode == 1 ? 2 : 1;
    format.nSamplesPerSec = static_cast<DWORD>(header->audioSampleRate);
    format.wBitsPerSample = 16;
    format.nBlockAlign = format.nChannels * format.wBitsPerSample / 8;
    format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
}

void WaveAudioRender::frameUpdate(AVData* data)
{
    // Com o som desligado, o SDK entrega blocos vazios.
    if (data == nullptr || data->data == nullptr || data->size == 0)
        return;
    std::lock_guard<std::mutex> guard(_state->mutex);
    auto& s = *_state;
    if (s.format.nChannels == 0)
        return;
    if (s.output == nullptr &&
        waveOutOpen(&s.output, WAVE_MAPPER, &s.format, 0, 0, CALLBACK_NULL) != MMSYSERR_NOERROR)
    {
        s.output = nullptr;
        return;
    }

    // Não bloqueia a thread do SDK: se todos os blocos estão na fila, este é descartado.
    for (auto& block : s.blocks)
    {
        if ((block.header.dwFlags & WHDR_INQUEUE) != 0)
            continue;
        if ((block.header.dwFlags & WHDR_PREPARED) != 0)
            waveOutUnprepareHeader(s.output, &block.header, sizeof(block.header));
        block.samples.assign(data->data, data->data + data->size);
        block.header = WAVEHDR{};
        block.header.lpData = reinterpret_cast<LPSTR>(block.samples.data());
        block.header.dwBufferLength = static_cast<DWORD>(block.samples.size());
        if (waveOutPrepareHeader(s.output, &block.header, sizeof(block.header)) == MMSYSERR_NOERROR)
            waveOutWrite(s.output, &block.header, sizeof(block.header));
        return;
    }
}

void WaveAudioRender::release()
{
    std::lock_guard<std::mutex> guard(_state->mutex);
    _state->close();
}
