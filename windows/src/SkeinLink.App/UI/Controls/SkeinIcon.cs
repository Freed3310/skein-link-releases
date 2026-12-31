using System.Globalization;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace SkeinLink.App.UI.Controls;

public sealed class SkeinIcon : UserControl
{
    private readonly record struct Prim(string Kind, string Data, bool Fill = false, bool Stroke = true, double StrokeWidth = 1.6, double Opacity = 1);

    private static readonly Dictionary<string, (double W, double H, Prim[] Prims)> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mirror-photo"] = (24,24,[
            new("path","F0 M3 3H21Q23.5 3 23.5 5.5V18.5Q23.5 21 21 21H3Q0.5 21 0.5 18.5V5.5Q0.5 3 3 3Z " +
                "M3 5H21Q21.5 5 21.5 5.5V15L17.6 11Q16.5 9.9 15.4 11L10.6 15.8L8.7 13.9Q7.6 12.8 6.5 13.9L2.5 17.9V5.5Q2.5 5 3 5Z",Fill:true,Stroke:false),
            new("circle","7.2,9,2.1",Fill:true,Stroke:false)]),
        ["mirror-back"] = (24,24,[new("path","M16 3L7 12L16 21",StrokeWidth:2.5)]),
        ["mirror-pc"] = (24,24,[new("rect","3.5,4.5,17,13,1.3"),new("path","M1 19.5H23")]),
        ["mirror-off"] = (24,24,[new("path","M3 2L22 21M7 3H20Q22 3 22 5V15M17 16H11Q9 16 9 14V8M6 8H4Q2 8 2 10V19Q2 21 4 21H15Q17 21 17 19")]),
        ["mirror-full"] = (24,24,[new("path","M3 10V3H10M3 3L10 10M14 14L21 21M14 21H21V14", StrokeWidth:2)]),
        ["mirror-rotate"] = (24,24,[
            new("path","M10 8.7H20Q21.6 8.7 21.6 10.3V20.4Q21.6 22 20 22H10Q8.4 22 8.4 20.4V10.3Q8.4 8.7 10 8.7ZM3.2 8.5V7.5Q3.2 4 6.7 4H12M9 1L12 4L9 7",StrokeWidth:1.75)]),
        ["mirror-unlock"] = (24,24,[
            new("rect","2,9.3,14.4,12.4,2.1",StrokeWidth:1.9),
            new("path","M13.6 10V7C13.6 1.15 22 1.15 22 7V9.1",StrokeWidth:1.85)]),
        ["mirror-control"] = (24,24,[
            new("path","M11.5 11.7Q11.5 11.1 12 11.5L17.45 16.9Q17.85 17.4 17.2 17.4H15L16.35 20.55C16.85 21.7 15.15 22.4 14.65 21.25L13.3 18.1L11.9 19.5Q11.5 19.85 11.5 19.25Z",Fill:true,Stroke:false),
            new("path","M12 2.7V5.8M5.4 5.4L7.6 7.6M2.7 12H5.8M5.4 18.6L7.6 16.4M18.2 12H21.3M16.4 7.6L18.6 5.4",StrokeWidth:1.85)]),
        ["mirror-home"] = (24,24,[new("circle","12,12,9")]),
        ["mirror-recent"] = (24,24,[new("rect","8,8,13,13,2"),new("path","M5 16Q2 16 2 13V5Q2 2 5 2H13Q16 2 16 5")]),
        ["home"] = (24, 24, [
            new("path", "M2.7 10.8L12 3.15L21.3 10.8 M18.9 8.82V5.25 M5.3 8.7V18.7Q5.3 20.25 6.85 20.25H17.15Q18.7 20.25 18.7 18.7V8.7", StrokeWidth: 1.8),
            new("rect", "9.6,13.7,4.8,6.6,0.65", Fill: true, Stroke: false)
        ]),
        ["clipboard"] = (24, 24, [
            new("path", "F0 M8.4 6.3V4.4Q8.4 2 10.8 2H17.8Q20.2 2 20.2 4.4V16.2Q20.2 18.6 17.8 18.6H15.5V19.6Q15.5 22.5 12.6 22.5H5.8Q2.9 22.5 2.9 19.6V9.2Q2.9 6.3 5.8 6.3Z " +
                "M12.3 3.4Q11 4.05 12.3 4.7H16.3Q17.6 4.05 16.3 3.4Z " +
                "M5.8 8H9.4V10.3Q9.4 12.3 11.4 12.3H13.8V19.6Q13.8 20.8 12.6 20.8H5.8Q4.6 20.8 4.6 19.6V9.2Q4.6 8 5.8 8Z " +
                "M10.9 7.8L13.9 10.8H11.5Q10.9 10.8 10.9 10.2Z", Fill: true, Stroke: false)
        ]),
        ["file"] = (24, 24, [
            new("path", "M14 3H6Q5 3 5 4V20Q5 21 6 21H18Q19 21 19 20V8Z", StrokeWidth: 1.7),
            new("path", "M14 3V8H19M9 12H15M9 16H15", StrokeWidth: 1.7)
        ]),
        ["folder"] = (24, 24, [
            new("path", "M3.0 6.5C3.0 5.4 3.9 4.5 5.0 4.5H8.8C9.5 4.5 10.1 4.8 10.5 5.4L11.7 7.0H19.0C20.1 7.0 21.0 7.9 21.0 9.0V17.5C21.0 18.6 20.1 19.5 19.0 19.5H5.0C3.9 19.5 3.0 18.6 3.0 17.5Z", StrokeWidth: 1.65),
            new("path", "M5.2 9.9H18.8", StrokeWidth: 1.5)
        ]),
        ["photo"] = (24, 24, [
            new("path", "M6.5 16.5L5.5 16.7Q3.6 17 3.25 15L2.1 8.5Q1.8 6.6 3.8 6.25L15.2 4.2Q17.2 3.85 17.55 5.85L17.85 7.6", StrokeWidth: 1.7),
            new("path", "F0 M8.6 6.75H19.5Q22.35 6.75 22.35 9.6V17.7Q22.35 20.55 19.5 20.55H8.6Q5.75 20.55 5.75 17.7V9.6Q5.75 6.75 8.6 6.75Z " +
                "M8.6 8.45H19.5Q20.65 8.45 20.65 9.6V15.7L17.8 12.7Q16.75 11.65 15.7 12.7L12.6 15.9L11.8 15.1Q10.9 14.2 10 15.1L7.45 17.65V9.6Q7.45 8.45 8.6 8.45Z", Fill: true, Stroke: false),
            new("circle", "11.1,11.6,1.55", Fill: true, Stroke: false)
        ]),
        ["more"] = (24, 24, [
            new("circle", "5.5,12,1.65", Fill: true, Stroke: false),
            new("circle", "12,12,1.65", Fill: true, Stroke: false),
            new("circle", "18.5,12,1.65", Fill: true, Stroke: false)
        ]),
        ["more-android"] = (24, 24, [
            new("rect", "7.5,3.7,9,16.6,1", Fill: true, Stroke: false, Opacity: 0.24),
            new("rect", "6,2.2,12,19.6,2", StrokeWidth: 1.5),
            new("path", "M10.8 5H13.2", StrokeWidth: 1.1),
            new("path", "M10.1 19.1H13.9", StrokeWidth: 1)
        ]),
        ["iphone"] = (24, 24, [
            new("rect", "6.2,2.2,11.6,19.6,2.8", StrokeWidth: 1.55),
            new("path", "M10.2 5.0H13.8", StrokeWidth: 1.5),
            new("path", "M10.0 19.0H14.0", StrokeWidth: 1.5)
        ]),
        ["phone"] = (24, 24, [
            new("rect", "6.2,2.2,11.6,19.6,2.8", StrokeWidth: 1.55),
            new("path", "M10.2 5.0H13.8", StrokeWidth: 1.5),
            new("path", "M10.0 19.0H14.0", StrokeWidth: 1.5)
        ]),
        ["gear"] = (24, 24, [
            new("circle", "12,12,3.1", StrokeWidth: 1.55),
            new("path", "M10.21 5.34L10.55 2.81L13.45 2.81L13.79 5.34L15.45 6.02L17.47 4.48L19.52 6.53L17.98 8.55L18.66 10.21L21.19 10.55L21.19 13.45L18.66 13.79L17.98 15.45L19.52 17.47L17.47 19.52L15.45 17.98L13.79 18.66L13.45 21.19L10.55 21.19L10.21 18.66L8.55 17.98L6.53 19.52L4.48 17.47L6.02 15.45L5.34 13.79L2.81 13.45L2.81 10.55L5.34 10.21L6.02 8.55L4.48 6.53L6.53 4.48L8.55 6.02Z", StrokeWidth: 1.5)
        ]),
        ["send-filled"] = (24, 24, [
            new("path", "M20.2 2.2L3.1 9.2C1.4 9.9 1.4 11.6 3.2 12.2L9.1 14.1L18.1 5.7Q18.6 5.4 18.3 5.9L9.9 14.9L11.8 20.8C12.4 22.6 14.1 22.6 14.8 20.9L21.8 3.8Q22.7 1.3 20.2 2.2Z", Fill: true, Stroke: false)
        ]),
        ["person"] = (24, 24, [
            new("circle", "12,7,4", StrokeWidth: 1.6),
            new("path", "M3.8 20C3.8 11 20.2 11 20.2 20Z", StrokeWidth: 1.6)
        ]),
        ["message"] = (24, 24, [
            new("path", "M12 3.5C6.5 3.5 2 7 2 11.6C2 13.8 3 15.5 4.7 17L3.2 21L8.1 19C9.4 19.5 10.7 19.7 12 19.7C17.5 19.7 22 16.2 22 11.6C22 7 17.5 3.5 12 3.5Z", StrokeWidth: 1.6)
        ]),
        ["send"] = (24, 24, [
            new("path", "M20.6 3.6L3.6 10.6L10.7 13.3L13.4 20.4L20.6 3.6Z", StrokeWidth: 1.55),
            new("path", "M10.7 13.3L20.6 3.6", StrokeWidth: 1.45)
        ]),
        ["scan"] = (24, 24, [
            new("path", "M4 8.5V6C4 4.9 4.9 4 6 4H8.5", StrokeWidth: 1.6),
            new("path", "M15.5 4H18C19.1 4 20 4.9 20 6V8.5", StrokeWidth: 1.6),
            new("path", "M20 15.5V18C20 19.1 19.1 20 18 20H15.5", StrokeWidth: 1.6),
            new("path", "M8.5 20H6C4.9 20 4 19.1 4 18V15.5", StrokeWidth: 1.6),
            new("path", "M9 7.3H12.2L15.6 10.7V16Q15.6 17 14.6 17H9Q8 17 8 16V8.3Q8 7.3 9 7.3ZM12.1 7.5V10Q12.1 10.8 12.9 10.8H15.4", StrokeWidth: 1.15)
        ]),
        ["arrow"] = (24, 24, [
            new("path", "M6 18L18 6M9.5 6H18V14.5", StrokeWidth: 1.65)
        ]),
        ["moon"] = (24, 24, [
            new("path", "M19.8 14.8C18.5 15.4 17.0 15.7 15.4 15.5C11.4 15.0 8.5 11.4 9.0 7.4C9.2 5.9 9.8 4.5 10.8 3.4C6.4 4.0 3.2 7.9 3.6 12.5C4.0 17.2 8.1 20.7 12.8 20.4C16.1 20.1 18.8 17.9 19.8 14.8Z", StrokeWidth: 1.6)
        ]),
        ["pause"] = (24, 24, [
            new("path", "M8.5 5.5V18.5M15.5 5.5V18.5", StrokeWidth: 2.1)
        ]),
        ["grid"] = (24, 24, [
            new("path", "M5.7 4.6H9.2Q10.3 4.6 10.3 5.7V9.2Q10.3 10.3 9.2 10.3H5.7Q4.6 10.3 4.6 9.2V5.7Q4.6 4.6 5.7 4.6Z " +
                "M14.8 4.6H18.3Q19.4 4.6 19.4 5.7V9.2Q19.4 10.3 18.3 10.3H14.8Q13.7 10.3 13.7 9.2V5.7Q13.7 4.6 14.8 4.6Z " +
                "M5.7 13.7H9.2Q10.3 13.7 10.3 14.8V18.3Q10.3 19.4 9.2 19.4H5.7Q4.6 19.4 4.6 18.3V14.8Q4.6 13.7 5.7 13.7Z " +
                "M14.8 13.7H18.3Q19.4 13.7 19.4 14.8V18.3Q19.4 19.4 18.3 19.4H14.8Q13.7 19.4 13.7 18.3V14.8Q13.7 13.7 14.8 13.7Z", StrokeWidth: 1.3)
        ]),
        ["sync"] = (24, 24, [
            new("path", "M4.95 6.9C6.53 4.7 9.1 3.3 12 3.3C16.8 3.3 20.7 7.2 20.7 12M19.05 17.1C17.47 19.3 14.9 20.7 12 20.7C7.2 20.7 3.3 16.8 3.3 12", StrokeWidth: 1.65),
            new("path", "M18.5 11.25Q17.85 11.25 18.2 11.85L20.35 15Q20.7 15.5 21.05 15L23.2 11.85Q23.55 11.25 22.9 11.25Z M5.5 12.75Q6.15 12.75 5.8 12.15L3.65 9Q3.3 8.5 2.95 9L0.8 12.15Q0.45 12.75 1.1 12.75Z", Fill: true, Stroke: false)
        ]),
        ["battery"] = (28, 16, [
            new("rect", "1.5,2.5,21.5,11,3.2", Fill: true, Stroke: false),
            new("path", "M25.2 5.7V10.3", Fill: false, Stroke: true, StrokeWidth: 2.2)
        ]),
        ["battery-charging"] = (28, 16, [
            new("path", "F0 M4.7,2.5 H19.8 C21.57,2.5 23,3.93 23,5.7 V10.3 C23,12.07 21.57,13.5 19.8,13.5 H4.7 C2.93,13.5 1.5,12.07 1.5,10.3 V5.7 C1.5,3.93 2.93,2.5 4.7,2.5 Z M13.6,3.4 L8.4,8.6 H11.9 L10.9,12.6 L16.1,7.4 H12.6 Z", Fill: true, Stroke: false),
            new("path", "M25.2 5.7V10.3", Fill: false, Stroke: true, StrokeWidth: 2.2)
        ]),
        ["next"] = (24, 24, [
            new("path", "M9 5.5L15.5 12L9 18.5", StrokeWidth: 1.75)
        ]),
        ["back"] = (24, 24, [
            new("path", "M15 5.5L8.5 12L15 18.5", StrokeWidth: 1.75)
        ]),
        ["down"] = (24, 24, [
            new("path", "M6 9L12 15L18 9", StrokeWidth: 1.75)
        ]),
        ["chevron-up"] = (24, 24, [
            new("path", "M6 15L12 9L18 15", StrokeWidth: 1.75)
        ]),
        ["chevron-down"] = (24, 24, [
            new("path", "M6 9L12 15L18 9", StrokeWidth: 1.75)
        ]),
        ["menu"] = (24, 24, [
            new("path", "M4 7H20M4 12H20M4 17H20", StrokeWidth: 1.7)
        ]),
        ["close"] = (24, 24, [
            new("path", "M6.5 6.5L17.5 17.5M17.5 6.5L6.5 17.5", StrokeWidth: 1.75)
        ]),
        ["search"] = (24, 24, [
            new("circle", "11,11,6.5", StrokeWidth: 1.6),
            new("path", "M15.8 15.8L20 20", StrokeWidth: 1.6)
        ]),
        ["people"] = (24, 24, [
            new("path", "M14.4 7.4C14.4 3.1 20.2 3.1 20.2 7.4C20.2 12.2 14.4 12.2 14.4 7.4ZM9.1 18.6C9.1 15.1 13.4 12.8 17.3 12.8C20.4 12.8 23.4 15.3 23.4 18.6Q23.4 19.5 22.4 19.5H10.1Q9.1 19.5 9.1 18.6Z", StrokeWidth: 1.35),
            new("path", "M3 8.3C3 4.4 8.4 4.4 8.4 8.3C8.4 12.6 3 12.6 3 8.3ZM8.1 13.7C4.8 12.9 0.7 15.5 0.7 18.6Q0.7 19.5 1.6 19.5H6.5", StrokeWidth: 1.35)
        ]),
        ["chat"] = (24, 24, [
            new("path", "M4.5 6.8C4.5 5.1 5.8 3.8 7.5 3.8H16.5C18.2 3.8 19.5 5.1 19.5 6.8V13.4C19.5 15.1 18.2 16.4 16.5 16.4H10.5L6.2 20.2V16.4C5.2 16.0 4.5 14.9 4.5 13.7Z", StrokeWidth: 1.55)
        ]),
        ["bell"] = (24, 24, [
            new("path", "M5 18Q3.5 18 4.6 16.4C6.5 14.2 6.5 13.5 6.5 10Q6.5 5.2 10.2 4.5C10.2 1.6 13.8 1.6 13.8 4.5Q17.5 5.2 17.5 10C17.5 13.5 17.5 14.2 19.4 16.4Q20.5 18 19 18ZM9.4 18C9.4 22.4 14.6 22.4 14.6 18", StrokeWidth: 1.5)
        ]),
        ["wifi"] = (24, 24, [
            new("path", "M3.2 9.4C8.1 5.0 15.9 5.0 20.8 9.4", StrokeWidth: 1.65),
            new("path", "M6.6 12.9C9.6 10.1 14.4 10.1 17.4 12.9", StrokeWidth: 1.65),
            new("path", "M9.9 16.3C11.1 15.1 12.9 15.1 14.1 16.3", StrokeWidth: 1.65),
            new("circle", "12,19.1,1.1", Fill: true, Stroke: false)
        ]),
        ["call"] = (24, 24, [
            new("path", "M6.5 4.0H9.6L11.0 7.8L8.9 9.5C10.2 12.0 12.0 13.8 14.5 15.1L16.2 13.0L20.0 14.4V17.5C20.0 18.9 18.9 20.0 17.5 20.0C10.0 19.6 4.4 14.0 4.0 6.5C4.0 5.1 5.1 4.0 6.5 4.0Z", StrokeWidth: 1.55)
        ]),
        ["screen"] = (24, 24, [
            new("path", "F0 M3.6 3.5H20.4Q23 3.5 23 6.1V16Q23 18.6 20.4 18.6H14V20.5H16V21.8H8V20.5H10V18.6H3.6Q1 18.6 1 16V6.1Q1 3.5 3.6 3.5Z " +
                "M3.6 5H20.4Q21.5 5 21.5 6.1V14.7H2.5V6.1Q2.5 5 3.6 5Z", Fill: true, Stroke: false)
        ]),
        ["lock"] = (24, 24, [
            new("rect", "5.5,10.5,13,10,2.2", StrokeWidth: 1.55),
            new("path", "M8.5 10.5V7.8C8.5 5.9 10.1 4.3 12.0 4.3C13.9 4.3 15.5 5.9 15.5 7.8V10.5", StrokeWidth: 1.55)
        ]),
        ["sun"] = (24, 24, [
            new("circle", "12,12,4", StrokeWidth: 1.55),
            new("path", "M12 2.8V5.1M12 18.9V21.2M2.8 12H5.1M18.9 12H21.2M5.5 5.5L7.1 7.1M16.9 16.9L18.5 18.5M18.5 5.5L16.9 7.1M7.1 16.9L5.5 18.5", StrokeWidth: 1.55)
        ]),
        ["info"] = (24, 24, [
            new("circle", "12,12,9", StrokeWidth: 1.55),
            new("path", "M12 11V16.5", StrokeWidth: 1.65),
            new("circle", "12,7.6,0.95", Fill: true, Stroke: false)
        ]),
        ["check"] = (24, 24, [
            new("path", "M5 12.5L9.5 17L19 7", StrokeWidth: 1.9)
        ]),
        ["link"] = (24, 24, [
            new("path", "M9.5 14.5L14.5 9.5", StrokeWidth: 1.6),
            new("path", "M8.8 10.8L6.8 12.8C5.4 14.2 5.4 16.4 6.8 17.8C8.2 19.2 10.4 19.2 11.8 17.8L13.8 15.8", StrokeWidth: 1.6),
            new("path", "M15.2 13.2L17.2 11.2C18.6 9.8 18.6 7.6 17.2 6.2C15.8 4.8 13.6 4.8 12.2 6.2L10.2 8.2", StrokeWidth: 1.6)
        ]),
        ["pin"] = (24, 24, [
            new("path", "M7.5 2.4H16.5Q17.7 2.4 16.8 3.5L14.2 6.1L14.7 10.4Q18 11.6 18 15H6Q6 11.6 9.3 10.4L9.8 6.1L7.2 3.5Q6.3 2.4 7.5 2.4Z", StrokeWidth: 1.55),
            new("path", "M12 15V21.8", StrokeWidth: 1.6)
        ]),
        ["pin-fill"] = (24, 24, [
            new("path", "M7.5 2.4H16.5Q17.7 2.4 16.8 3.5L14.2 6.1L14.7 10.4Q18 11.6 18 15H6Q6 11.6 9.3 10.4L9.8 6.1L7.2 3.5Q6.3 2.4 7.5 2.4Z", Fill: true, Stroke: true, StrokeWidth: 1.2),
            new("path", "M12 15V21.8", StrokeWidth: 1.8)
        ]),
        ["number"] = (24, 24, [
            new("path", "M9.5 4.5L7.5 19.5M16.5 4.5L14.5 19.5M4.5 9.5H19.5M4 14.5H19", StrokeWidth: 1.65)
        ]),
        ["trash"] = (24, 24, [
            new("path", "M4.5 7H19.5M9.5 7V4.5H14.5V7M7 7L8 19.5H16L17 7", StrokeWidth: 1.55)
        ]),
        ["copy"] = (24, 24, [
            new("rect", "8.5,8.5,11,11,2", StrokeWidth: 1.55),
            new("path", "M15.5 8.5V6.5C15.5 5.4 14.6 4.5 13.5 4.5H6.5C5.4 4.5 4.5 5.4 4.5 6.5V13.5C4.5 14.6 5.4 15.5 6.5 15.5H8.5", StrokeWidth: 1.55)
        ]),
        ["external-link"] = (24, 24, [
            new("path", "M14 4.5H19.5V10M19.5 4.5L11 13", StrokeWidth: 1.6),
            new("path", "M18.5 14V18C18.5 19.1 17.6 20 16.5 20H6C4.9 20 4 19.1 4 18V7.5C4 6.4 4.9 5.5 6 5.5H10", StrokeWidth: 1.55)
        ]),
        ["clock"] = (24, 24, [
            new("circle", "12,12,8.5", StrokeWidth: 1.55),
            new("path", "M12 7.5V12L15.2 14", StrokeWidth: 1.6)
        ]),
        ["music"] = (24, 24, [
            new("path", "M9.5 17.5V6.5L19 4.5V15.5", StrokeWidth: 1.65),
            new("circle", "7,17.5,2.5", StrokeWidth: 1.55),
            new("circle", "16.5,15.5,2.5", StrokeWidth: 1.55)
        ]),
        ["play-fill"] = (24, 24, [
            new("path", "M8.6 5.2L19.0 12L8.6 18.8Z", Fill: true, Stroke: false)
        ]),
        ["pause-fill"] = (24, 24, [
            new("rect", "6.5,5,4,14,1.2", Fill: true, Stroke: false),
            new("rect", "13.5,5,4,14,1.2", Fill: true, Stroke: false)
        ]),
        ["prev"] = (24, 24, [
            new("rect", "5.5,5.5,2.4,13,1.0", Fill: true, Stroke: false),
            new("path", "M18.2 5.9L9.4 12L18.2 18.1Z", Fill: true, Stroke: false)
        ]),
        ["skip-next"] = (24, 24, [
            new("rect", "16.1,5.5,2.4,13,1.0", Fill: true, Stroke: false),
            new("path", "M5.8 5.9L14.6 12L5.8 18.1Z", Fill: true, Stroke: false)
        ]),
        ["sliders"] = (24, 24, [
            new("path", "M4 7H20M4 12H20M4 17H20", StrokeWidth: 1.6),
            new("circle", "9,7,2", Fill: true, Stroke: false),
            new("circle", "15,12,2", Fill: true, Stroke: false),
            new("circle", "10,17,2", Fill: true, Stroke: false)
        ]),
        ["thumbs-up"] = (24, 24, [
            new("path", "M7 11V20H4.5C3.9 20 3.5 19.6 3.5 19V12C3.5 11.4 3.9 11 4.5 11H7Z", StrokeWidth: 1.55),
            new("path", "M7 11L10.8 4.2C11.4 3.3 12.8 3.6 12.9 4.7L13 9.5H18.4C19.6 9.5 20.5 10.6 20.2 11.8L18.8 17.8C18.5 19.1 17.4 20 16.0 20H7", StrokeWidth: 1.55)
        ]),
        ["thumbs-up-fill"] = (24, 24, [
            new("path", "M7 11V20H4.5C3.9 20 3.5 19.6 3.5 19V12C3.5 11.4 3.9 11 4.5 11H7Z", Fill: true, Stroke: false),
            new("path", "M7 11L10.8 4.2C11.4 3.3 12.8 3.6 12.9 4.7L13 9.5H18.4C19.6 9.5 20.5 10.6 20.2 11.8L18.8 17.8C18.5 19.1 17.4 20 16.0 20H7Z", Fill: true, Stroke: false)
        ]),
        ["thumbs-down"] = (24, 24, [
            new("path", "M7 13V4H4.5C3.9 4 3.5 4.4 3.5 5V12C3.5 12.6 3.9 13 4.5 13H7Z", StrokeWidth: 1.55),
            new("path", "M7 13L10.8 19.8C11.4 20.7 12.8 20.4 12.9 19.3L13 14.5H18.4C19.6 14.5 20.5 13.4 20.2 12.2L18.8 6.2C18.5 4.9 17.4 4 16.0 4H7", StrokeWidth: 1.55)
        ]),
        ["thumbs-down-fill"] = (24, 24, [
            new("path", "M7 13V4H4.5C3.9 4 3.5 4.4 3.5 5V12C3.5 12.6 3.9 13 4.5 13H7Z", Fill: true, Stroke: false),
            new("path", "M7 13L10.8 19.8C11.4 20.7 12.8 20.4 12.9 19.3L13 14.5H18.4C19.6 14.5 20.5 13.4 20.2 12.2L18.8 6.2C18.5 4.9 17.4 4 16.0 4H7Z", Fill: true, Stroke: false)
        ]),
        ["volume-low"] = (24, 24, [
            new("path", "M6 9.5H9.5L14.5 5.5V18.5L9.5 14.5H6Z", Fill: true, Stroke: true, StrokeWidth: 1.2)
        ]),
        ["volume-high"] = (24, 24, [
            new("path", "M4.5 9.5H7.8L12.5 5.5V18.5L7.8 14.5H4.5Z", Fill: true, Stroke: true, StrokeWidth: 1.1),
            new("path", "M15.8 9.2C17.0 10.7 17.0 13.3 15.8 14.8", StrokeWidth: 1.55),
            new("path", "M18.3 6.8C20.5 9.6 20.5 14.4 18.3 17.2", StrokeWidth: 1.55)
        ]),
        ["sound"] = (24, 24, [
            new("path", "M4.5 9.2H7.8L12.6 5.2V18.8L7.8 14.8H4.5C3.9 14.8 3.5 14.4 3.5 13.8V10.2C3.5 9.6 3.9 9.2 4.5 9.2Z", StrokeWidth: 1.55),
            new("path", "M16.0 9.0C17.3 10.6 17.3 13.4 16.0 15.0", StrokeWidth: 1.55),
            new("path", "M18.8 6.5C21.1 9.5 21.1 14.5 18.8 17.5", StrokeWidth: 1.55)
        ]),
        ["find-android"] = (28, 28, [
            new("rect", "9.1,5.5,9.8,17,1.9", StrokeWidth: 1.5),
            new("path", "M12.5 7.3H15.5M12.2 20.7H15.8", StrokeWidth: 0.95),
            new("path", "M5.7 10.9C4.3 12.7 4.3 15.3 5.7 17.1M3.3 8.5C0.7 11.6 0.7 16.4 3.3 19.5M22.3 10.9C23.7 12.7 23.7 15.3 22.3 17.1M24.7 8.5C27.3 11.6 27.3 16.4 24.7 19.5", StrokeWidth: 1.35)
        ]),
        ["find-phone"] = (24, 24, [
            new("rect", "8.2,4.2,7.6,15.6,1.8", StrokeWidth: 1.55),
            new("path", "M5.4 8.2C4.2 10.5 4.2 13.5 5.4 15.8M3.0 6.2C1.2 9.8 1.2 14.2 3.0 17.8", StrokeWidth: 1.45),
            new("path", "M18.6 8.2C19.8 10.5 19.8 13.5 18.6 15.8M21.0 6.2C22.8 9.8 22.8 14.2 21.0 17.8", StrokeWidth: 1.45)
        ]),
        ["stop"] = (24, 24, [
            new("rect", "6,6,12,12,2.2", Fill: true, Stroke: false)
        ]),
        ["barcode"] = (24, 24, [
            new("path", "M4 8.5V6C4 4.9 4.9 4 6 4H8.5M15.5 4H18C19.1 4 20 4.9 20 6V8.5M20 15.5V18C20 19.1 19.1 20 18 20H15.5M8.5 20H6C4.9 20 4 19.1 4 18V15.5", StrokeWidth: 1.6),
            new("path", "M7.5 8.5V15.5M10.5 8.5V15.5M13.5 8.5V15.5M16.5 8.5V15.5", StrokeWidth: 1.55)
        ]),
        ["creditcard"] = (24, 24, [
            new("rect", "3,5.5,18,13,2.2", StrokeWidth: 1.55),
            new("path", "M3.2 9.8H20.8", StrokeWidth: 1.6),
            new("path", "M7 14.5H11", StrokeWidth: 1.55)
        ]),
        ["upload-box"] = (24, 24, [
            new("path", "M12 3.5V14.8", StrokeWidth: 1.65),
            new("path", "M8.0 7.5L12 3.5L16.0 7.5", StrokeWidth: 1.65),
            new("path", "M8.2 10.5H6.4C5.3 10.5 4.4 11.4 4.4 12.5V18.5C4.4 19.6 5.3 20.5 6.4 20.5H17.6C18.7 20.5 19.6 19.6 19.6 18.5V12.5C19.6 11.4 18.7 10.5 17.6 10.5H15.8", StrokeWidth: 1.6)
        ]),
        ["list"] = (24, 24, [
            new("circle", "4.8,6.5,1.25", Fill: true, Stroke: false),
            new("circle", "4.8,12.0,1.25", Fill: true, Stroke: false),
            new("circle", "4.8,17.5,1.25", Fill: true, Stroke: false),
            new("path", "M9.0 6.5H20.0M9.0 12.0H20.0M9.0 17.5H20.0", StrokeWidth: 1.65)
        ]),
        ["drive"] = (24, 24, [
            new("rect", "3.0,6.2,18.0,11.6,2.4", StrokeWidth: 1.6),
            new("path", "M3.2 13.8H20.8", StrokeWidth: 1.5),
            new("circle", "17.4,15.8,0.95", Fill: true, Stroke: false)
        ]),
        ["eye"] = (24, 24, [
            new("path", "M2.8 12C5.2 7.5 8.5 5.4 12 5.4C15.5 5.4 18.8 7.5 21.2 12C18.8 16.5 15.5 18.6 12 18.6C8.5 18.6 5.2 16.5 2.8 12Z", StrokeWidth: 1.55),
            new("circle", "12,12,2.8", StrokeWidth: 1.55)
        ]),
        ["pencil"] = (24, 24, [
            new("path", "M4.5 19.5L8.2 18.6L19.0 7.8C19.8 7.0 19.8 5.7 19.0 4.9C18.2 4.1 16.9 4.1 16.1 4.9L5.3 15.7Z", StrokeWidth: 1.55),
            new("path", "M14.2 6.8L17.1 9.7", StrokeWidth: 1.45)
        ]),
        ["duplicate"] = (24, 24, [
            new("rect", "8.2,8.2,12.2,12.2,2.2", StrokeWidth: 1.55),
            new("path", "M15.8 8.2V6.0C15.8 4.8 14.8 3.8 13.6 3.8H6.0C4.8 3.8 3.8 4.8 3.8 6.0V13.6C3.8 14.8 4.8 15.8 6.0 15.8H8.2", StrokeWidth: 1.55),
            new("path", "M14.3 11.4V17.2M11.4 14.3H17.2", StrokeWidth: 1.55)
        ]),
        ["video"] = (24, 24, [
            new("rect", "3.0,6.5,12.6,11.0,2.2", StrokeWidth: 1.55),
            new("path", "M15.6 10.2L20.8 7.2V16.8L15.6 13.8Z", StrokeWidth: 1.55)
        ]),
        ["download"] = (24, 24, [
            new("path", "M12 3.8V14.8", StrokeWidth: 1.65),
            new("path", "M7.8 10.8L12 15.0L16.2 10.8", StrokeWidth: 1.65),
            new("path", "M5.0 19.2H19.0", StrokeWidth: 1.65)
        ]),
        ["check-circle"] = (24, 24, [
            new("circle", "12,12,8.8", StrokeWidth: 1.55),
            new("path", "M8.3 12.2L10.8 14.7L15.8 9.4", StrokeWidth: 1.65)
        ]),
        ["check-circle-fill"] = (24, 24, [
            new("path", "F0 M12 2.5A9.5 9.5 0 1 1 12 21.5A9.5 9.5 0 1 1 12 2.5ZM10.7 16.4L6.8 12.5L8.2 11.1L10.7 13.6L15.8 8.0L17.2 9.4Z", Fill: true, Stroke: false)
        ]),
        ["square"] = (24, 24, [
            new("rect", "4.0,4.0,16.0,16.0,3.2", StrokeWidth: 1.55)
        ]),
        ["check-square"] = (24, 24, [
            new("rect", "4.0,4.0,16.0,16.0,3.2", Fill: false, Stroke: true, StrokeWidth: 2.2),
            new("path", "M8.2 12.3L10.8 14.9L16.0 9.4", Fill: false, Stroke: true, StrokeWidth: 2.2)
        ]),
        ["paperclip"] = (24, 24, [
            new("path", "M20.4 11.4L11.8 20.0A5.2 5.2 0 0 1 4.4 12.6L13.4 3.6A3.4 3.4 0 0 1 18.2 8.4L9.4 17.2A1.6 1.6 0 0 1 7.1 14.9L15.1 6.9", StrokeWidth: 1.55)
        ]),
        ["globe"] = (24, 24, [
            new("circle", "12,12,8.8", StrokeWidth: 1.55),
            new("path", "M3.3 12H20.7M12 3.3V20.7M4.6 7.4Q12 10.1 19.4 7.4M4.6 16.6Q12 13.9 19.4 16.6", StrokeWidth: 1.05),
            new("path", "M12 3.3C6.5 3.3 6.5 20.7 12 20.7C17.5 20.7 17.5 3.3 12 3.3Z", StrokeWidth: 1.1)
        ]),
        ["mic"] = (24, 24, [
            new("rect", "8.5,2,7,12,3.5", Fill: true, Stroke: false),
            new("path", "M6.0 11.4A6.0 6.0 0 0 0 18.0 11.4M12 17.4V20.8M8.8 20.8H15.2", StrokeWidth: 1.55)
        ]),
        ["mic-off"] = (24, 24, [
            new("rect", "8.5,2,7,12,3.5", Fill: true, Stroke: false),
            new("path", "M6.0 11.4A6.0 6.0 0 0 0 18.0 11.4M12 17.4V20.8M8.8 20.8H15.2M4.0 4.0L20.0 20.0", StrokeWidth: 1.55)
        ]),
        ["compose"] = (24, 24, [
            new("path", "M11.5 4.2H6.4A2.6 2.6 0 0 0 3.8 6.8V17.6A2.6 2.6 0 0 0 6.4 20.2H17.2A2.6 2.6 0 0 0 19.8 17.6V12.5M18.4 3.6A1.9 1.9 0 0 1 21.1 6.3L12.0 15.4L8.4 16.2L9.2 12.6Z", StrokeWidth: 1.55)
        ]),
        ["minus-circle"] = (24, 24, [
            new("path", "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12ZM6 11V13H18V11Z", Fill: true, Stroke: false)
        ]),
        ["checkmark-message"] = (24, 24, [
            new("path", "M20.2 11.2A7.8 7.8 0 0 1 12.2 18.6C10.9 18.6 9.6 18.3 8.5 17.8L4.2 19.4L5.6 15.4A7.6 7.6 0 0 1 4.2 11.2A7.8 7.8 0 0 1 12.2 3.8A7.8 7.8 0 0 1 20.2 11.2Z", StrokeWidth: 1.5),
            new("path", "M8.8 11.4L11.0 13.6L15.4 9.0", StrokeWidth: 1.65)
        ]),
        ["phone-hangup"] = (24, 24, [
            new("path", "M3.2 14.4C7.8 9.9 16.2 9.9 20.8 14.4L19.0 17.0C18.5 17.7 17.5 17.8 16.9 17.2L14.8 15.3C14.3 14.8 14.1 14.1 14.2 13.4C12.7 13.1 11.3 13.1 9.8 13.4C9.9 14.1 9.7 14.8 9.2 15.3L7.1 17.2C6.5 17.8 5.5 17.7 5.0 17.0Z", StrokeWidth: 1.55)
        ]),
        ["cursor-motion"] = (24, 24, [
            new("path", "M10.2 5.2L10.2 18.8L13.7 15.6L16.3 20.8L18.6 19.7L16.0 14.5L20.4 14.2Z", Fill: true, Stroke: false),
            new("path", "M3.2 8.2H7.2M2.2 12.2H6.8M4.0 16.2H7.2", StrokeWidth: 1.75)
        ]),
        ["alert-circle"] = (24, 24, [
            new("circle", "12,12,9.2", StrokeWidth: 1.75),
            new("path", "M12 7.5V12.8", StrokeWidth: 2.0),
            new("circle", "12,16.5,1.05", Fill: true, Stroke: false)
        ]),
        ["grid-3x3"] = (24, 24, [
            new("rect", "3.5,3.5,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "9.9,3.5,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "16.3,3.5,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "3.5,9.9,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "9.9,9.9,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "16.3,9.9,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "3.5,16.3,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "9.9,16.3,4.2,4.2,1.0", StrokeWidth: 1.4),
            new("rect", "16.3,16.3,4.2,4.2,1.0", StrokeWidth: 1.4)
        ]),
    };

    private static readonly Dictionary<string, XDocument> SvgCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Viewbox _viewbox;
    private readonly Canvas _canvas;
    private readonly List<Shape> _strokeShapes = [];
    private readonly List<Shape> _fillShapes = [];
    private string _iconName = string.Empty;

    public static readonly DependencyProperty IconNameProperty = DependencyProperty.Register(
        nameof(IconName), typeof(string), typeof(SkeinIcon),
        new PropertyMetadata(string.Empty, OnIconPropertyChanged));

    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush), typeof(Brush), typeof(SkeinIcon),
        new PropertyMetadata(new SolidColorBrush(Colors.White), OnStrokeBrushChanged));

    public string IconName
    {
        get => (string)GetValue(IconNameProperty);
        set => SetValue(IconNameProperty, value);
    }

    public Brush StrokeBrush
    {
        get => (Brush)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public IReadOnlyList<UIElement> RenderedElements => _canvas.Children.ToList();

    public SkeinIcon()
    {
        _canvas = new Canvas();
        _viewbox = new Viewbox { Stretch = Stretch.Uniform, Child = _canvas };
        Content = _viewbox;
        IsHitTestVisible = false;
    }

    private static void OnIconPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SkeinIcon icon) icon.Load((string)e.NewValue);
    }

    private static void OnStrokeBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SkeinIcon icon) icon.ApplyBrush((Brush)e.NewValue);
    }

    private void Load(string name)
    {
        if (_iconName == name && _canvas.Children.Count > 0 && ReferenceEquals(Content, _viewbox)) return;
        _iconName = name;
        if (!ReferenceEquals(Content, _viewbox)) Content = _viewbox;
        _canvas.Children.Clear();
        _strokeShapes.Clear();
        _fillShapes.Clear();

        if (string.IsNullOrWhiteSpace(name)) return;
        if (BuiltIn.TryGetValue(name, out var def))
        {
            _canvas.Width = def.W;
            _canvas.Height = def.H;
            foreach (var p in def.Prims)
            {
                Shape shape = p.Kind switch
                {
                    "path" => new Microsoft.UI.Xaml.Shapes.Path
                    {
                        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), p.Data)
                    },
                    "circle" => BuildCircle(p.Data),
                    "rect" => BuildRect(p.Data),
                    _ => new Microsoft.UI.Xaml.Shapes.Path()
                };
                if (p.Opacity != 1) shape.Opacity = p.Opacity;
                if (p.Stroke)
                {
                    shape.StrokeThickness = p.StrokeWidth;
                    shape.StrokeStartLineCap = PenLineCap.Round;
                    shape.StrokeEndLineCap = PenLineCap.Round;
                    shape.StrokeLineJoin = PenLineJoin.Round;
                    _strokeShapes.Add(shape);
                }
                if (p.Fill) _fillShapes.Add(shape);
                _canvas.Children.Add(shape);
            }
            ApplyBrush(StrokeBrush);
            return;
        }

        LoadFromSvgFile(name);
    }

    private static Ellipse BuildCircle(string spec)
    {
        var parts = spec.Split(',');
        double cx = ParseDouble(parts[0], 12);
        double cy = ParseDouble(parts[1], 12);
        double r = ParseDouble(parts[2], 1);
        var e = new Ellipse { Width = r * 2, Height = r * 2 };
        Canvas.SetLeft(e, cx - r);
        Canvas.SetTop(e, cy - r);
        return e;
    }

    private static Rectangle BuildRect(string spec)
    {
        var parts = spec.Split(',');
        double x = ParseDouble(parts[0], 0);
        double y = ParseDouble(parts[1], 0);
        double w = ParseDouble(parts[2], 0);
        double h = ParseDouble(parts[3], 0);
        double rx = parts.Length > 4 ? ParseDouble(parts[4], 0) : 0;
        var rect = new Rectangle { Width = w, Height = h, RadiusX = rx, RadiusY = rx };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        return rect;
    }

    private void LoadFromSvgFile(string name)
    {
        try
        {
            if (!SvgCache.TryGetValue(name, out var doc))
            {
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", $"{name}.svg");
                if (!File.Exists(path)) return;
                doc = XDocument.Load(path);
                SvgCache[name] = doc;
            }
            var root = doc.Root;
            if (root is null) return;
            var viewBox = (root.Attribute("viewBox")?.Value ?? "0 0 24 24").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            _canvas.Width = viewBox.Length >= 4 ? ParseDouble(viewBox[2], 24) : 24;
            _canvas.Height = viewBox.Length >= 4 ? ParseDouble(viewBox[3], 24) : 24;

            foreach (var elem in root.Descendants())
            {
                var local = elem.Name.LocalName;
                if (local == "path")
                {
                    var d = elem.Attribute("d")?.Value;
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    var path = new Microsoft.UI.Xaml.Shapes.Path
                    {
                        Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), d),
                        StrokeThickness = ParseDouble(elem.Attribute("stroke-width")?.Value, 1.8),
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    };
                    var fill = elem.Attribute("fill")?.Value ?? "none";
                    if (fill != "none") _fillShapes.Add(path);
                    var stroke = elem.Attribute("stroke")?.Value ?? "currentColor";
                    if (stroke != "none") _strokeShapes.Add(path);
                    _canvas.Children.Add(path);
                }
                else if (local == "circle")
                {
                    double cx = ParseDouble(elem.Attribute("cx")?.Value, 0);
                    double cy = ParseDouble(elem.Attribute("cy")?.Value, 0);
                    double r = ParseDouble(elem.Attribute("r")?.Value, 0);
                    var e = new Ellipse { Width = r * 2, Height = r * 2 };
                    Canvas.SetLeft(e, cx - r);
                    Canvas.SetTop(e, cy - r);
                    var fill = elem.Attribute("fill")?.Value ?? "none";
                    if (fill != "none") _fillShapes.Add(e);
                    var stroke = elem.Attribute("stroke")?.Value ?? "currentColor";
                    if (stroke != "none")
                    {
                        e.StrokeThickness = ParseDouble(elem.Attribute("stroke-width")?.Value, 1.8);
                        _strokeShapes.Add(e);
                    }
                    _canvas.Children.Add(e);
                }
                else if (local == "rect")
                {
                    double x = ParseDouble(elem.Attribute("x")?.Value, 0);
                    double y = ParseDouble(elem.Attribute("y")?.Value, 0);
                    double w = ParseDouble(elem.Attribute("width")?.Value, 0);
                    double h = ParseDouble(elem.Attribute("height")?.Value, 0);
                    double rx = ParseDouble(elem.Attribute("rx")?.Value, 0);
                    var rect = new Rectangle { Width = w, Height = h, RadiusX = rx, RadiusY = rx };
                    Canvas.SetLeft(rect, x);
                    Canvas.SetTop(rect, y);
                    var fill = elem.Attribute("fill")?.Value ?? "none";
                    if (fill != "none") _fillShapes.Add(rect);
                    var stroke = elem.Attribute("stroke")?.Value ?? "currentColor";
                    if (stroke != "none")
                    {
                        rect.StrokeThickness = ParseDouble(elem.Attribute("stroke-width")?.Value, 1.8);
                        _strokeShapes.Add(rect);
                    }
                    _canvas.Children.Add(rect);
                }
            }
            ApplyBrush(StrokeBrush);
        }
        catch
        {
        }
    }

    private void ApplyBrush(Brush brush)
    {
        foreach (var s in _strokeShapes) s.Stroke = brush;
        foreach (var f in _fillShapes) f.Fill = brush;
    }

    private static double ParseDouble(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
