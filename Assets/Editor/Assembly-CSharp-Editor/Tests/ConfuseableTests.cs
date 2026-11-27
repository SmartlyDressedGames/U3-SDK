////////////////////////////////////////////////////////////////////////////////////////
// This file is part of the U3 SDK: https://github.com/smartlydressedgames/u3-sdk/    //
// Please refer to the included LICENSE.txt for copyright notice and license details. //
////////////////////////////////////////////////////////////////////////////////////////
using NUnit.Framework;
using Unturned.SystemEx;

internal class StringConfuseableTests
{
	[TestCase("Unturned", "Unturned")]
	[TestCase("Hello, world!", "Helloworld")]
	[TestCase("ａｄｍｉｎ", "adrnin")] // fullwidth
	[TestCase("𝐚𝐝𝐦𝐢𝐧", "adrnin")] // math bold
	[TestCase("ⓐⓓⓜⓘⓝ", "adrnin")] // circled
	[TestCase("⒜⒟⒨⒤⒩", "adrnin")] // parenthesized
	[TestCase("ᵃᵈᵐⁱⁿ", "adrnin")] // superscript
	[TestCase("a̷d̷m̷i̷n̷", "adrnin")]// combining overlays
	[TestCase("a.d-m_i n", "adrnin")] // separators
	[TestCase("ad\u200Bmin", "adrnin")] // zero-width space
	[TestCase("ad\u00ADmin", "adrnin")] // soft hyphen
	[TestCase("ad\U000E0061min", "adrnin")] // tag char
	[TestCase("аdmіn", "adrnin")] // Cyrillic а, і
	[TestCase("αdmιn", "adrnin")] // Greek
	public void CanonicalizeId(string input, string expected)
	{
		string actual = input.CanonicalizeId();
		Assert.AreEqual(expected, actual);
	}
}
