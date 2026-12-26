using UnityEngine;

namespace GTAO
{
    // 64x64 blue-noise texture for the sampling offsets: r = slice direction, g = step offset.
    // Blue noise has no repeating pattern on screen (unlike the 4x4 Bayer grid it replaced, whose dots and lines
    // were visible with the blur off), and almost no low-frequency error, so what is left looks like fine grain.
    // Generated once with the void-and-cluster method (Ulichney 1993; Gaussian energy, sigma 1.5, toroidal), two
    // independent patterns, each value 0..255 used exactly 16 times. Script: test-cubi/rumore-blu/bn.py.
    static class GTAOBlueNoise
    {
        public const int Size = 64;

        public static Texture2D Create()
        {
            byte[] rg = System.Convert.FromBase64String(Data);
            var px = new Color32[Size * Size];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(rg[2 * i], rg[2 * i + 1], 0, 255);
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true)   // linear: values read back exactly
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                hideFlags = HideFlags.HideAndDontSave,
                name = "GTAO_BlueNoise"
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);   // no longer readable from the CPU: frees the managed copy
            return tex;
        }

        // Rows from y = 0 (texture bottom), x fastest, (r, g) byte pairs
        const string Data =
            "0QEwlqzsg2g9uV33jRkCW8CtmApKQKml5NdVHQBJS7SGLTj9cEPun0HOrHoQN21s4ou4SnIPFISDJyz0uWfmfl0dLZKPLwCtssqdA3Y2QKim/GV+" +
            "fDxJaKccDbzvQZQiaKGfCiNDwn4AxbP5O19vR4sEwX3r35ZcVZ9uba8zkfR71UwlxKPnUg04t5LbckXUdI8YeMnmgBMlu5J+65jG4BZWzpCRaAbr" +
            "YimcEvyWivg7IpWlWuvduUBQ7BUEqocxpPnaxWxs/E1Z9spiFd/gd1EnJZbOzhit2FGC+MN/P94HU92Nh+rvpnRO4g4h3PaPCGpGMLGzNiMCy9bk" +
            "PFPqfQ9CnXUdw2IR1OJ5yy8D/EKr8eEyX8oQTNZdZvAzOXt1Xxv6wSgBsrLeUzLdTbu8RRbR8mYlMb52nJds3E3LyIw6WhEFuNZBhoUmKqBnR7jI" +
            "j1vwCLHplSxSdCoCcbWwM1fKvHJIEy4vorVVg5AmqrxbztT+IpV+cfpFohAgjWO6sBb9XET+lYcnJ6ekT1STvB8fOGSJnviKQyW1qpwJIM27nqDm" +
            "QoNuPcl0GaZ5Yc4WZIGrs00Bfv8RPtFkrgskRXa38JmaQBvl4Q6nv/aMChR38TWkEEhphvzhpJ7iYRwX9qp5/Q9aZ9jOaxfzQp7FQXQZ5lSdDFjZ" +
            "xbdFnIgqzO4t3H+YzjVutPNjCHnD+WmIz65T2b4FovZ1xQtt0t3yTVEsCV7kHobQU/uWC+aNK+qFOwzd01TuyDCnWyX55ZFy1u9gH057z6lyMzdt" +
            "VuLVPUd/52SIwMsaPskCP2HwiIkzSMojk5ezwvw8fAjcXA56L+qJqxKGtjtw9g1Y8WtSq8CAAwY50rNLVRqI3OkyEw9/cPJQAy4qfOdCWRiCjDa3" +
            "j3po8sW8I5P0LgNNrsBDJvafmnFykD4YpXmEwBqJRKUHMarCKWCO+gXNvFaUmiEgobO12FUwI5S5WpIO0NNKbKa85+UieU8UN46d5GKyuMz4NFFj" +
            "PcLtHit+2wSXx2s+4lWgwe5tGvDWnzDBR0ifyiaYsOVsvZKmOuHIYh3+rDvYoxcSpUE8Zbercnpc8NhdHctVDbn0AUnJ6985b1u6FOhSgdzEB/pG" +
            "SIboEn+5yfdsUQUH3nB8//O3b3snLt+cCQVxOl+uw1YE0etFJSCTi20ApqDL75BOXtCqpTvnHSFK+HWkXiyRi6gMcYG3YuHuXhzTPEpa4A24lWQp" +
            "7sNGBXVZ/dNViIDl1AYt1aEZi0PEsjQu52Vjro8gTJos05v7Vq82i2duF5+gKGPqEnZAMv+PMKyc5EZMFCCtp1niu1CW+T9n8NekK4ijWXHS/EFX" +
            "CNjddB8qe5QFYdM2gXG5kI5GKBPFXUDiBj7/tx4jhHc5rZaLG/p7cAjUo1CKeA6TuO0usJUp6VQVuk2W+2oLhWrggZSn2COA/8cSasQC8nYMONYe" +
            "sMR84NGuLECvyNdfW92CFsODZjfU0Ddi6YkXE4LGzo8QHXjp3oQaC62sgzDxvVtHNuHAEf79U7sUDPPYz6wMvul2gMvalmP9Tla/2woJ9M/GLDO4" +
            "+R5Tqyjj4zJOac8aBn5m88c6eCGvqT797AMYPdxWQA96M63kXEx1vZGbJO/mWDsPVWb1jHAAkKMZJqtp48kLnIsDoPV2QEOs/nYmSbS1M19FOMfJ" +
            "cGUw57uXmRxusayEPz+SoGorMn9cOJ/xTyCyUCYAyi+ciOSic0Cna1BNiYav83NDwxSdz2u6h0SyoTnFnmAk29pPXiuYe8m+UqeT99GWMrPihj8n" +
            "vtZQRKOAATCW/rvRDlBJ8/C3JkY+71ZX+Lkec8geY9uZMFHvbQL0nZH3VkzkihYPTnrZUgrT5msgxKRT3+ezZoUH+4cYnGvgOq2Kbw/FRBQt7WG+" +
            "3J4gAj9i1aAWfzVY+I4f+9sAWXHzGImHArO9zSxmdukOJbdhYEIEF6TzHWOECPySbM3KtIKcJh3dgsY0dXWYlbwNb4CoLDLi5JEEwr9a3Yemzh1z" +
            "vRQBuJ/X9imJ9SeffjNLCsjyeBkCl0PTIkp0wsJh3zamz/ZFevWxU+15kyEA0rrhZjTsyY3uYg2rL0XUfU8Q4reZSexsDO5BRZ2pE/aJJ97feX3K" +
            "8VFlqc/gFG8wFuxdQz9oa5y9Mt5ZGOrGAjvO1IGjTUqwZYwIOKISIoVFYeDZM3mZMmBoRLbE0WSa4u+mY30vW/QnvbDSczcTlPQEgEoWIY5bJs61" +
            "GZfDOn5Z/YycdRAjTLfNagOvwXrnH5S1Jj7RLaJ6HPmEVNfVZzmMukwEw506KpODSjuyt5f2WCi41grt9wquohVghvhGqyls3xIW+l+y8zx08krG" +
            "62IorUGAqRzO7kWvEwZakDsiGUq1uIzbTo2a/A/OVqXqKWRSvebbp6BkN9twBkrpJK1WETL/tFJ7leVDmulxnjNbX4j+0XlpNb7AplkiB3A6laBX" +
            "EP6rbiLS2O0LDntO4ZgeedWrjYlLVno43o2/JqVR/edojJskuoEm19Jyq5DEDJbs+0ELy4dx4YihOvz/dXKnztk3CwXjaWs7+Fh/ka7cLryLbnYM" +
            "EcfzQI2D526kxt5CaqHTwiIYOthXBhs3pcfGD07zCE7fBZOF+eCtxc0O6axcMPtIchy3sPBiY8c/5KcCc0kuIcLMILFm5Dh8VQONvwxFx84/WIQX" +
            "BzBdThe8cSVRoLJVXxMm331SBrXLGCucVYOA5Du9pBwW6kED1EEaiP0zP/3HVlmfBi648Tkeg2II3ZAx93+/V4KK8PbabxKrhyazm2jqQl8XNXhL" +
            "Lu5wex7eiMQ0llN4iiwqjL44B2j7umH82HGgFvVDCNPQnXVpNDDbmFW5+eOindr+iXY12N2GHPjGqe0tS5O81mFfku/zTrgoI6DHe4vHuWZotJkd" +
            "VNOqlSUanePUsmZOHZrHh7AEPm5e6xWlrbwqKmJJPt+bgu87IsrYFlS2jp+1HkdewonaCaZVBNbS+pkX56l/0kiCljIQmUHshWWzuCUe8fyv2ZMQ" +
            "HXl4YywASK3uPLtenQh2NT1qj8qrATJ65TUVEESucGHd92BH8SIsnuf2A3TCS2647nuEZEMKfNT5K1H25KtvyqE91h5IZpDVu5dwGsxYMrF8bZ6L" +
            "xvbwdgDY4y2ZvRPvZTv1nkRvG0lc6ctYIg7q3LpMVwfgkW0xmldOghKsZFHr9LQ2zc1uiQwcJsRhmPXiA7PVSxryb6OevtPfho8A0ZwKSYoM4HQ0" +
            "T1WGkd0HE+80N9rNF4+odDC5lVoRRywU7pAB+3hN+Q4ZeNy4BP5RCLrSDis5UGoBKpNZRXyoO2u+IYK3sARzyKGQOCWvoodiccIvrBl1zOI7wuUK" +
            "ejvCkkQbAbZZSpTorG7Q9UtDinjAG1qMgCf3WFBsKUHBH/5zMzqyt5B90hKmwzjosi1MqJZaWB+7++U/YxbQ53p+vLaL2lNxyqo0x1rmojOCZvye" +
            "ZUfh46mngWnQx675/w0ihdziUVEu8u59DzzZv035AYXFLfHzoxxfQgWdivHVczHMo+GDfuCaOif/VX+oFBCi1DBd6upAxbcMC/lqhKrGWOl6pMpb" +
            "WtAUQeqtIWN8ffvbzZpvxAJSiaUh16yURyffYGU2GgG0h5gm5EUrjbHWPyCOgyG9Sxf06xA1jXxKWm7Qn5cJL89lu6iNEG1r/EVhFpjXP1qCjLzO" +
            "/mGpIxyxXVr2LSZmxgYR2mbAK3/cLra6bZsPOKZ53rGNL9CfPRQZUOEoJv75a2qJmCHE1GMODUIqcaQC7oQ5MVRs/wgIyzado+r1vkJVhPQOoWkM" +
            "61QT8tNvwTmYmGFUNa/IJBi8tD/tF4WzZdtAIxnPqOgtr812Hp/dPA22UAMqf3HdSkW1DJKkb/FQr7dAoBXpk1fsOmrPBIZRJN5elDJGedrrZ5G6" +
            "pZRFAIijtuM9UVGW37aN8r8qRt95rsnqlr2+WHf3kUfWeCggcdfRZk22v3Z8w1imMwl2zQtj5tWjEHeN4N46clr0IIGaQ/STVFPjh4grSMh3Dafj" +
            "ZW/s/Jk2xpXjwwvo14sYTfDHh3tA93tbG0eV2fulTP6/F5xk+MsEBrH1ZHkOPMjFMTACEPL5GTSrXjaB9clfSR1f3hsPj2Qr6YMWDlexwTwFmO8V" +
            "rDMf39ckpEL1irbuRinOgiP9UEyToAMLwlnZxq8SMf9+pcIBDWC29vdNNJPPJXxTE6o6EYRgZnlDN5sbL2rTKgWiysmqGmKGCCl6c9nCFSZFg8NU" +
            "UqkoIN7scV7mfZSxem7Vw2YagKUHEbSZjnyn9ElAK9q1pEDIq2mI/WOAnMY1T46PRPsBX4qyJxZru4Y/+m++xGkm8uR/N0Opb3UIY9g1Y9sotZt6" +
            "WDMRurnZRoTmyavvIyn6ucLUdf+xkVjjawf0cic5w7Lj0TNErZBgtHbolzXwzoCPtEtP1R+cxd5XQCmKntnNT0z/5zEz0GwK87mHbtpRcxf43S5Z" +
            "4AcU61aq/nBuA+DPXXjJTaefB+U/AhurrWItlaOEF9T9Kbrik79BR/Eccp7g7YsQJ2aXF1xCzXOPoVVWAgnpqiBd3kaWtDjchplJ7G1gmAgi8ehZ" +
            "0BI2mxts1wk6uJ8ZayusVEEM7+0QKrplI753dNKsElfFlFojBPGgOR2QTSvNoXdGryHH2io5npgVLfLcUmHei5c1XdPURkv35QhdS4yxUBAaeKaS" +
            "yWgF0UdWxIpsrvX3B5N0HjTjuj+jhTsZis5MMgyBuyLcVBQUtX72rkMyhXgL1qdEZfeQhwfk+GfR9g2PgcDZdZGsXpT6BJtEVdusGCfnl387w9Op" +
            "aXW8v4/SPWrmiQ29glTAtT73eg0xw7QfbvPseYkaDbh5bszrNVvem2v46iM05n4Hoz0Xx9UurVA/0Ny0HWfwxH3uZ3HJmKzz/b90a6H6XUCBwQDi" +
            "xpVVHruk/cBKKclZejtaq48CNtK0XmYdLz9Ezn/oAIc5KeJoc6H9RboBgWHp6AkRozsi9WgLT+apf2IX2GmShRs+y68RUTebwcwnMrOkmyEAh8HC" +
            "KzmJUF24vXv7qGNsLedSDoN9vziUAEiQDyzksBkfXU8uA0amIM/qjjUp2mlpTZT8GWF0gCsOtdrtxiV23UhOMP6zF/PHfekVrVjXpsD4ir9KMRPT" +
            "YPwkJ1FOOH36mX2w0F70KTWiBUTt07GeVuX9b3/apA5TYPeOaN1CQvHQdwyucAvZ1pYcKz39kBvnmaBfE6X/2Fz8slrUSDXbnmXt5ISL1S/BXY8O" +
            "UKKp0ycBz6w+OePnmrAPjkEcpp4C6cGClZpzTaLZDrVqNCxxXAsckulWn3DKsY6Qq7vV1lwZuUwRy5d3xcGI7UoiJVdrBJkqQoTeugZIjvzQAxZ8" +
            "XFaS9Eyt9xeZXlTMs0N4hQHfz8FoRDciJHBxmozKUw+8fWzFB0KnsxXbb3359RFBhnbyxLEbXk+AcNg2VvtyY4ckXtYlET5q4ChQjpDv98ajS3va" +
            "tRM/hAUd8D5yYxXwiTEwikn/cD0eFOJjeIzHuBP516cpOWPrryB4azCo5by1JCSQyjM2gm7u6AIntspUSjG1CH7u6IKevcYYA+zbOiKilyVL/eNy" +
            "Wxq2Uz65xCB0mVLtBYgz0qgGILq9UueqGHP0v889rvyEoyEFvV5Bgggk0bMn8maj1+FIyCkIxaHicZ/Z7wKylVmspc89NfV0qUl0zb1h8pke08SH" +
            "STai72tk2uAQxX9KwqcUbZ6QYdX2dx6vQZPYVRQ0RqrsZneIPbz7V8gLLpeA6yA0lIvg3i9VnC/qYsycafL7fJHMNQ5n4J6JS1gJt+l2YM/WQnXm" +
            "7JtUOIxo+1B5LJV3rklStWUiAFV+vCpt0lEJ8YsKLd5akwIYhnw9CptQW8T+EwlLip4/CPF0lB9e3EU52BWE9zIflWOp0GAUivi31V1JqQSF8Q5r" +
            "YdKkSOrGz6tOBwxtZMm8EBy3i0NNHwoyRJawRN8pLKF8CrozNuCkIBG+lBI1cMLRqAUMvjOWv/kSz/eBN+vXm7o0ROf8H2N/waHaXpUo7K9Q19/2" +
            "ECzTroLmKHq91Vc7qbQq+raU/FkHva+gckvu6wk6yKIscPkjGpYxx98uuaeOikIqBHhpXLDl/kCCotv/PHNy3bmp2dV3a8nvBl+Nze/tVGh0lf1S" +
            "KYi0qmf+HkhJgMzkXBzsW4QObTiiYYwUIMhvjZpHGMB9Mkj8HsWtQi9auKGRbm6OOVzMJuu7c18CiN1PeQo40Fh6yjAZiVTD2wV7g0nAbl2Y38p4" +
            "TVJr4yUT9vjCm30dMbuhgCMnV5CuTvUVEoeaVicCWLCjHUJKx4EOGduvifVHN85f6CiEkt2zdTKcbSOpQI3N2g6w6vtOb8UJ4a802LkT825nhtIE" +
            "ed9dHiE86MtOAJ7/GpePEUvsyC8XsaVmi/TmDULiuWmQsB9Fs+njDwY8faDxHRG32ESXZ1fXGDnt8kZX0tUCBI7mMcBhOeP6g8X4jLr1bJslwag8" +
            "YtUcAp14V8AE16QLPFkWyuX1r0RXwLYiLExghao+B+ODXFp4pZkOTTzlnbsIkPl3v7ao5AVIZn62NDbF+XKY12ma7iIlQW2qnFcvJ2La65Q6LaF/" +
            "WbLA/j5jq4V2yDQBsrCIdccUaKaZNnix7WLJeUmfqSM8bx01VnfqCI/l1G04T7qg8eV+HTBs+u6+oWgji3wDANjmdnX+nYcX09FBpPckIezZOnCt" +
            "5SbDYI00Sfk1DYVk2aj113xV0qNfGitJvoBD6NXIDpHD1PZ6ABfMVIfyFsnWTSwGktFeNcyZG+zoU06SDc3hZTmEufQoRWkZF8zCUW6m19oytRVc" +
            "eyNLjeS7cC0RisZEZbSTOFGEJlDy2EOYlzYcWTv0oL4VMHVTtpKUBUnIiPYrEVSlFszXUG+eHINaKkMUJfILZ67hhroRA1pbrHKIEk84fvqnpnK5" +
            "Umj9GmyXsXUJ5fdaQyabe2kdvEMr46oJW8URJNaYntyJhfTpBA+WRP8uodLMpAHzlw8qzKpaRfvXmQoWreHOu3kTxWhkyeGuwQlTau9+J/BewM9m" +
            "AYK9Uf93eN20be8ao+vNO5DJwLClju8/Tyjik8z7djL/pzHB408eizwAuD8kh5reODngrYgVJb/cpX7PA/zztI4vdZz8T4NyTbXqBTE0WGiyvXWU" +
            "vv1ATmF7tjn2ZVx/i9nmCSB2hMjtYjlBDamo/SslhY0HR2zcr7KMEeRDNdqiL2S6HZeeQzspX74tjRDb6k4xcYIHZ9OWeDmvI0yfzwaDZSGV7cts" +
            "YMvo59IjC8PEVkf2YYuqR79uVAylWTiHy2pG7hzWxDqs+wpbeqnO8SQeTIEKAOLBLBh44R2xyyQ3PnKovE9MKG7yoZFeMPmBSFW46ukeMZfWXkco" +
            "E4yApu8aROTMAeD+BaOXeH8JtmFqIVL8AcDWUxjmtBbrbEwNvODaY0KwsS4InI5bSnxvo4EJ8GoUK3btNNkcO+WYZB8UvdwNm4AzGmSQ4dBAe5lI" +
            "6MqIYmusqm+QndxLUIiw9gfB/Y6d6C6x3wMVb4rd2Q0a0FtzmsJ9Oh75n8XIc1fysV0phos4bmRL0shL+PI+q9yWqn38N8SbRiV7imLwi54qQYCS" +
            "Ggn52HlHMBX0+KgyJ9i1u46e0Br/gpexw+iAzbM3Vl9xrfHDkFIfKLkQW5wYLcfjUz737g8tPcqgBn9Y1RtkahM2WH+vzcZKKLlzn7A107E9BPB8" +
            "u6NnUfoLCM50ScO1EsnrjqwZIbJaLg0/j9gfE3OzL2qQyvVdDLfGL+bCqFls/1F9oL29b1yyF5HeQjx6WFIMw09ibQI9TQl09/oqnKpGAO1Lddfk" +
            "grL626VXOY0fHYBey9hhlvF0GupIoIzRyBLoXHmaQiDu+E9kj04A73FnFNVRICrmkTc8k+Ufm3ZgDzjqg1jYgKThe2/PyExMn+lgAbz4IUegGzx7" +
            "WOgCF9I8OKbkJw/n1wWUXmnhwRGb/eM6uNMiodUsjY5IGM3chyzfA7OkajovZAaDcwvUx7ekn38pD3ZDs68vJuRAq4M6/yG8ld8JPKKFzRIzj/4p" +
            "wp2VReKLfLPXbargH6RQ+vxCtZoKKGfDKAXrjzUewF3xhRKn3jRVkdXdcq3yZpTQvokfYYzMcVBFhSzB7ygDp3OTLiGDfqnx77ZcXKPGE4JhaDmV" +
            "G8yYGMz/RL6SQ+z1NihOuerxC2fFxZfda2ADqn4r+ExfCL1wbc8eqFvmqMhBFWL8rl8YBkjBZ1TJLH9kLbrN1pZs9PBRSq+la/oFvoYoOtqsbYG/" +
            "MQq0TBsrRKF8Au7zVRuomsk4gfWwbE3O0lf13kdrGBF2QDHnvwrpS322/PHDW1JI8HuvLluaEHFr385Mi5FaNDsZ+oxRAdPtt3JNks6vMPPzJIlX" +
            "3nN6Pg2A1KovL/jsvX4DE47Q3YUUB0o3d4s6G8a2GGWYOeN5t5p1EkxS/YAJ9I6ZyXRi7aLBLUjVeAbc/q4ZEmBGjYEgBp+vZUvLwuKZA3KSrEDZ" +
            "HzehIW+GC954pyEE3NKBWf6sGAaozt13efobpI1TKridFQ7Ld1yliklGBbO4ACu/7N+MTlfMg5icP+2pN/OxS1+uoeLlVwCciTDb210KQ+0pQNHJ" +
            "GuWcH2w94dE1GPhXEjG0kWm5QCyZYzOP5enIvz42tvAKiYkkT/umM2kZ0JJXd7vGMhDXtIxlPOnBi5obLT227EVgBbKfSsEv2oFn1uI/P+nsMRkS" +
            "2dOZ6maTTyyfacoNEXQ/IGTaI2pSHHWR93AmFrrGavWqdCPAfor0WaauWWnoi7yrJGBWuq2EebJN4uZpgAzG+FRMvdRwJRNy+p13HN/SNFy7gPnO" +
            "KGXn4YNTFvr0lUs/oiLtTwLGTWzmgn6dZSryFS7LXedDaBMdhZytbV++gqPDezY3+1m/9xyfbbiz8eeI0Viou+M1xcwM7IQ+0YJHAf9NNyfHohUY" +
            "kdcHLGgDN/jOMIXgAwfbQSmglCMOyPJ1H6WFA6u3S0GR4CRoU6iYPRoGe7ZHRA2lsACUL2BxxL0o8GmcsjFe+8zBIk7E44p+sZTsCpamvvP/UTKE" +
            "yyQi+VFlcgsQxIaERhbwSSgxd6cLA4D/G5xFVZwlNrZbYBiomeRlzbJnTf7YTn27s3eToO1PQpSabb79ZnzRUzbqpjVjhtRdAO/clWJSrgvF9fLD" +
            "X5LY7p0kyodx6D2t31YK1YUL1nwbrpAPOyGh1BNtTrp0QQxcJb9tK0/NAQSd3/NJkZGw2eSsLyfU5ZNjU8eh6DxGwYGSFW5089mwjOH6djHUkwgR" +
            "5n5wMzOW++gfP0/UDxBwwvoqHM5SErK2d5JIEOTQMa6YGjww7LwPjH52QC4GT7JwLtZUYf89JMu1FXSNqWdCQ/jbc1/diVg7+gLQ/j4m4NrHe6o9" +
            "f47Up2ZdPbQKG8o+XHOdU2rRAnnMkv4hYGvb3i7EVKfLCARLjRkrdqW7U0iL3CGspQnAhl8h4Wm98KeCMFyDqt4+Btr2ZI9KFvt6Pr58atjLYy3N" +
            "pSDn3o+maQ/ktIcZAZiYd1D48Scx41iXui0Mt63qe6qTkSllo7CHmlkNN/fraRfVuS7ieXjjSJsj/fcQtbQ3OoMJHbyuoAgq7j2gYiLoZrRH0PhY" +
            "wO87Ku1ey8RHbgHPmleCuSKjYkbNHETuooZsLCijy8StI1Rs/aEb9YwVUkFvnRlczf9FgR9Ju/FiwtsyyKQVTYq56ASW9itwRxDsVg/Pah26Rgbm" +
            "9lUespcWRUSF8CsJpsfaYYwyFYVQnevyw15H1nFTiYpA+bgcfpXlfLM6EqKBBW2IDuWWHXo68/c5j9kTSTXpzI+UFm7t4cAAXHdB5uiKCbyhBUdP" +
            "t7D0gtvUNgi1O3rH8CahjjpVfAwpbKPNa38GW8eiZEUegbbeOTTlvVOG1nJ9JWjGzH6un1a7/IoRS2UewLp73aVHbSQmfZvq6BW/s151D9HSSC8l" +
            "mPNaZ9vKJrS3c1ab01JnphUttNZzeQX7rA9WvzRCh7WdVRwYcDqHXM/gKZF4MQTsm25duJKTCWdT18pyEt/3skbswBfhODzWfx/Ww58qb5nLaoTw" +
            "HAdC0amVKDbh6QRZcyPIaJn1O6nydS8C02UHweCrVzMTSi3H+QCVXVCqctn0DT2XyTOeTPoTM/AdvqQBx+KIZi5K/6nIWn0t2WgKnfrUufDcljjM" +
            "ZCLtZ6fEQRHFUiEr++PTGzCnjQVlN66FkkpZnSD9s4xSaf7uilQAuVsZq037qJU9xvpeZ4oAPtnrPiTPTpexNgzrWcuTlEP4sQyFj89np5t39Ns2" +
            "IIiuvxdQjIED50nTaiiGjdxfRD/uhFizngtB5WiDJMmk9kYgdnwtTFINmqnCfRLnW0nVoob5anpFraZcdUbl+iOa2skEJHFf87WbBxBAMqvaD0b7" +
            "4nMt4XKNCl44FPO4Fpueg7mwYAyQe+gXgVvdQL8idFT7dTTnZ9RMJQF8PN3EFmJu6fy+HHyk41uxrwp3l8tj/iYlDca8mOAiEj23oesHXY/TNq/B" +
            "AXD1/iM8jrHkGzKJDMrqAb8+Futav7h6QmSAEsXoNHTQL4bRYeTCd6bMIImTNb6wUCTRyXvesHdOStQhff8KUdHhH8A+omeHJ9wPqJs4GrjlGLdG" +
            "kavyVYGanS1IrjE9X3MeBM3rPDf2Dqyff3HSRG3bklhU7oNvNNKVXRvfjKBsKrtZfQZMz7R0czKtWpKbLNWBiPEUDSug0v1PT6iowxSERE7vkXcn" +
            "V2D3SGrSFAvvf6JGJKDmLmjrKcT5azeOcC67Zp709Qerb9nIVBHAhn1dJfDQwFYGLOYJytVgqd3+wpmUU0d41xe2xFZL6ecVOXohjvW70BsGSsG1" +
            "+BE37eCIW9cwl9FkGfT/uELhYB/Za080maLQti7vZJIaPHoL4ve9GSm+Cag=";
    }
}
