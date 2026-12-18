// Twins of the exports whose argument lists are too long for the browser: the Mono interpreter passes at most 12
// integer-class and 12 floating-point arguments to a native function. A twin takes the same arguments in an array
// of 8-byte slots, one per parameter in declaration order, and calls the original. A slot holds the bytes of an
// argument that fits it, else the address of the argument. ProGPU.Backend.Native (NativePackedCalls) writes them.

#include "progpu_native.h"
#include "progpu_native_document_flow.h"
#include "progpu_native_mil.h"
#include "progpu_native_text_flow.h"
#include "progpu_native_text_hinting.h"
#include "progpu_native_text_source.h"

#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <utility>

namespace {

template <typename T>
T read_slot(const std::uint64_t& slot) noexcept
{
    if constexpr (sizeof(T) <= sizeof(std::uint64_t)) {
        T value;
        std::memcpy(&value, &slot, sizeof(T));
        return value;
    } else {
        const T* value = nullptr;
        std::memcpy(&value, &slot, sizeof(value));
        return *value;
    }
}

template <typename R, typename... A, std::size_t... I>
R invoke_packed(R (*function)(A...), const std::uint64_t* slots, std::index_sequence<I...>)
{
    return function(read_slot<A>(slots[I])...);
}

// A wrong count means that the managed declaration and this build of the engine disagree: there is no status to
// report that every caller understands, and reading the slots anyway would read past the array.
template <typename R, typename... A>
R call_packed(R (*function)(A...), const std::uint64_t* slots, std::uint32_t count)
{
    if (slots == nullptr || count != sizeof...(A)) {
        std::abort();
    }
    return invoke_packed(function, slots, std::index_sequence_for<A...>{});
}

} // namespace

#define PROGPU_NATIVE_PACKED_CALL(name)                                                                 \
    extern "C" PROGPU_NATIVE_API auto name##_packed(const std::uint64_t* slots, std::uint32_t count)      \
        -> decltype(call_packed(&name, slots, count));                                                  \
    extern "C" PROGPU_NATIVE_API auto name##_packed(const std::uint64_t* slots, std::uint32_t count)      \
        -> decltype(call_packed(&name, slots, count))                                                   \
    {                                                                                                   \
        return call_packed(&name, slots, count);                                                        \
    }

PROGPU_NATIVE_PACKED_CALL(progpu_native_document_arrange_with_content_measurement)
PROGPU_NATIVE_PACKED_CALL(progpu_native_document_arrange_with_positioned_paragraphs)
PROGPU_NATIVE_PACKED_CALL(progpu_native_document_arrange_with_rows)
PROGPU_NATIVE_PACKED_CALL(progpu_native_geometry_stroke_query)
PROGPU_NATIVE_PACKED_CALL(progpu_native_mil_channel_set_viewport3d_scene_materials)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_get_excluded_flow_paragraph_requirements)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_get_excluded_flow_paragraph_requirements_at)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_get_floating_flow_paragraph_requirements)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_collapsed_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_configured_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_continued_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_excluded_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_excluded_flow_paragraph_at)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_floating_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_flow_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_hinted_source_paragraph)
PROGPU_NATIVE_PACKED_CALL(progpu_native_text_context_layout_inline_flow_paragraph)
