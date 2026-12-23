#ifndef PROGPU_NATIVE_GLYPH_GROWTH_INTERNAL_HPP
#define PROGPU_NATIVE_GLYPH_GROWTH_INTERNAL_HPP

#include <cstdint>

namespace progpu::native::text::detail {

// The glyphs to reserve for one input scalar. Three are enough for most
// scripts. A Nastaliq font builds an Arabic letter from its skeleton, its dots
// and their spacing: up to four glyphs remain, and more exist in between.
constexpr std::uint32_t glyph_growth(std::uint32_t code_point) noexcept {
    const bool arabic =
        (code_point >= 0x0600U && code_point <= 0x06FFU) ||
        (code_point >= 0x0750U && code_point <= 0x077FU) ||
        (code_point >= 0x0870U && code_point <= 0x08FFU) ||
        (code_point >= 0xFB50U && code_point <= 0xFDFFU) ||
        (code_point >= 0xFE70U && code_point <= 0xFEFFU);
    return arabic ? 8U : 3U;
}

} // namespace progpu::native::text::detail

#endif
