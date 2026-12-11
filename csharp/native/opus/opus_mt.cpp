#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <exception>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <stdexcept>
#include <string>
#include <vector>

#include "ctranslate2/translator.h"
#include "sentencepiece_processor.h"

namespace {
void check(const absl::Status& status) {
    if (!status.ok())
        throw std::runtime_error(status.ToString());
}

void load_tokenizer(sentencepiece::SentencePieceProcessor& tokenizer, const std::string& path) {
    std::ifstream stream(std::filesystem::u8path(path), std::ios::binary);
    if (!stream)
        throw std::runtime_error("Unable to open SentencePiece model: " + path);
    const std::string model{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    check(tokenizer.LoadFromSerializedProto(model));
}

class PinnedModelReader final : public ctranslate2::models::ModelFileReader {
public:
    PinnedModelReader(const std::string& path, bool shared_vocabulary)
        : ModelFileReader(path), shared_vocabulary_(shared_vocabulary) {}

    std::unique_ptr<std::istream> get_file(const std::string& name, bool binary) override {
        if (name == "config.json" || name == "model.bin" ||
            (shared_vocabulary_ && name == "shared_vocabulary.json") ||
            (!shared_vocabulary_ && (name == "source_vocabulary.json" || name == "target_vocabulary.json")))
            return ModelFileReader::get_file(name, binary);
        return nullptr;
    }

private:
    bool shared_vocabulary_;
};

ctranslate2::models::ModelLoader model_loader(const std::string& path, bool shared_vocabulary) {
    auto reader = std::make_shared<PinnedModelReader>(path, shared_vocabulary);
    ctranslate2::models::ModelLoader loader(reader);
    loader.compute_type = ctranslate2::ComputeType::INT8;
    return loader;
}

struct Model {
    sentencepiece::SentencePieceProcessor source;
    sentencepiece::SentencePieceProcessor target;
    ctranslate2::Translator translator;
    bool append_eos;

    Model(const std::string& path, bool append_eos, bool shared_vocabulary)
        : translator(model_loader(path, shared_vocabulary)),
          append_eos(append_eos) {
        load_tokenizer(source, path + "/source.spm");
        load_tokenizer(target, path + "/target.spm");
    }

    std::string translate(const char* text, size_t length) {
        std::vector<std::string> pieces;
        check(source.Encode(absl::string_view(text, length), &pieces));
        ctranslate2::TranslationOptions options;
        options.max_decoding_length = 512;
        std::string result;
        for (size_t offset = 0; offset < pieces.size(); offset += 256) {
            auto end = std::min(offset + 256, pieces.size());
            std::vector<std::string> chunk(pieces.begin() + offset, pieces.begin() + end);
            if (append_eos)
                chunk.emplace_back("</s>");
            const auto translations = translator.translate_batch({std::move(chunk)}, options);
            std::string decoded;
            check(target.Decode(translations.at(0).hypotheses.at(0), &decoded));
            if (offset != 0)
                result += ' ';
            result += decoded;
        }
        return result;
    }
};

char* copy(const char* value) noexcept {
    const auto size = std::strlen(value) + 1;
    auto* output = static_cast<char*>(std::malloc(size));
    if (output)
        std::memcpy(output, value, size);
    return output;
}
}

extern "C" __declspec(dllexport) void* opus_open(const char* path, int append_eos, int shared_vocabulary, char** error) noexcept {
    *error = nullptr;
    try {
        return new Model(path, append_eos != 0, shared_vocabulary != 0);
    } catch (const std::exception& e) {
        *error = copy(e.what());
    } catch (...) {
        *error = copy("Unable to load the OPUS-MT model.");
    }
    return nullptr;
}

extern "C" __declspec(dllexport) int opus_translate(void* model, const char* text, size_t length, char** output) noexcept {
    try {
        *output = copy(static_cast<Model*>(model)->translate(text, length).c_str());
        return *output ? 0 : 1;
    } catch (const std::exception& e) {
        *output = copy(e.what());
    } catch (...) {
        *output = copy("OPUS-MT translation failed.");
    }
    return 1;
}

extern "C" __declspec(dllexport) void opus_close(void* model) noexcept {
    delete static_cast<Model*>(model);
}

extern "C" __declspec(dllexport) void opus_free(char* value) noexcept {
    std::free(value);
}
